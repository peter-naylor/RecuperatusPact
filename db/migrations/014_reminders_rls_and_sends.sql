-- Migration 014: reminders — RLS, updated_at, unique constraint,
--                reminder_sends dedup table, and get_due_reminders() function.
--
-- The reminders table was created directly in Supabase (not via migration).
-- This migration hardens it for production use.
--
-- Architecture (same pattern as journey emails):
--   1. reminders rows are created/updated by the user via /pact/{id}.
--   2. Every 30 min, the ASP.NET ReminderWorker calls get_due_reminders()
--      to get candidates whose send-window has arrived.
--   3. The worker sends the email, then inserts a reminder_sends row so
--      the same reminder is never sent twice in one calendar day.
--
-- Frequency modes:
--   daily            — fire at reminder_time every day
--   on_scheduled_days — fire at reminder_time; C# worker skips if frequency
--                       target already met for current period
--   one_hour_before  — fire at 23:xx (11pm) in user's local timezone;
--                       reminder_time is ignored for this mode

-- ---- 1. Harden the reminders table ----------------------------------------

-- updated_at so edits are auditable.
alter table public.reminders
    add column if not exists updated_at timestamptz not null default now();

-- One reminder per PACT per user (v1 constraint; can be relaxed later if
-- users want multiple reminders per PACT, e.g. morning + evening).
alter table public.reminders
    drop constraint if exists reminders_pact_user_key;

alter table public.reminders
    add constraint reminders_pact_user_key
    unique (pact_id, user_id);

-- ---- 2. RLS on reminders ---------------------------------------------------

alter table public.reminders enable row level security;

drop policy if exists "users can read their own reminders"   on public.reminders;
drop policy if exists "users can insert their own reminders" on public.reminders;
drop policy if exists "users can update their own reminders" on public.reminders;
drop policy if exists "users can delete their own reminders" on public.reminders;

create policy "users can read their own reminders"
    on public.reminders for select
    using (auth.uid() = user_id);

create policy "users can insert their own reminders"
    on public.reminders for insert
    with check (auth.uid() = user_id);

create policy "users can update their own reminders"
    on public.reminders for update
    using  (auth.uid() = user_id)
    with check (auth.uid() = user_id);

create policy "users can delete their own reminders"
    on public.reminders for delete
    using (auth.uid() = user_id);

-- ---- 3. reminder_sends — deduplication table ------------------------------

create table if not exists public.reminder_sends (
    id            uuid        primary key default gen_random_uuid(),
    reminder_id   uuid        not null references public.reminders(id) on delete cascade,
    user_id       uuid        not null references auth.users(id)       on delete cascade,
    -- Date is stored in the user's local timezone so "one per day" means
    -- one per calendar day in the user's timezone, not UTC.
    sent_date     date        not null,
    sent_at       timestamptz not null default now(),
    status        text        not null default 'sent'
                              check (status in ('sent', 'failed')),
    error         text,

    -- Core dedup constraint: never send the same reminder twice on the same day.
    unique (reminder_id, sent_date)
);

comment on table public.reminder_sends is
    'Deduplication log for reminder emails. One row per reminder per local calendar '
    'day. The ReminderWorker in the ASP.NET app writes here after each successful or '
    'failed send. The get_due_reminders() function excludes reminders already in this '
    'table for today.';

-- Service role only — users don't need to query their send history via REST.
alter table public.reminder_sends enable row level security;

create index if not exists reminder_sends_reminder_date_idx
    on public.reminder_sends (reminder_id, sent_date);

-- ---- 4. get_due_reminders() — called by ReminderWorker every 30 min --------
--
-- Returns all active reminders whose send-window has arrived in the user's
-- local timezone and that haven't already been sent today.
--
-- Window logic:
--   one_hour_before  → local hour = 23 (11pm)
--   daily / on_scheduled_days → local hour = reminder_time's hour
--
-- The worker fires every 30 minutes. Using the full hour as the window (not
-- just the first 30 min) means a reminder at 08:45 will fire at the first
-- worker run after 08:xx. The reminder_sends unique constraint ensures the
-- email is sent exactly once per day even if the worker runs twice in the
-- same hour.

create or replace function public.get_due_reminders()
returns table (
    reminder_id       uuid,
    pact_id           uuid,
    user_id           uuid,
    user_email        text,
    display_name      text,
    user_timezone     text,
    pact_title        text,
    frequency_value   integer,
    frequency_type_id text,
    reminder_time     time,
    frequency_id      text
)
language plpgsql
security definer
set search_path = public
as $$
begin
    return query
    select
        r.id                                                             as reminder_id,
        r.pact_id,
        r.user_id,
        au.email                                                         as user_email,
        coalesce(au.raw_user_meta_data->>'display_name', au.email)       as display_name,
        coalesce(pu.timezone, 'UTC')                                     as user_timezone,
        p.title                                                          as pact_title,
        p.frequency_value,
        p.frequency_type_id,
        r.reminder_time,
        r.frequency_id
    from   public.reminders r
    join   auth.users  au on au.id = r.user_id
    join   public.users pu on pu.id = r.user_id
    join   public.pacts  p  on p.id  = r.pact_id
                            and p.status_id = 'active'
                            and p.user_id   = r.user_id
    where  r.is_active = true

      -- User must be on a plan that allows reminders.
      and  exists (
               select 1
               from   public.user_subscriptions us
               join   public.plans pl on pl.id = us.plan_id
               where  us.user_id       = r.user_id
                 and  us.status        = 'active'
                 and  pl.allow_reminders = true
           )

      -- Not already sent today (date evaluated in user's own timezone).
      and  not exists (
               select 1
               from   public.reminder_sends rs
               where  rs.reminder_id = r.id
                 and  rs.sent_date   =
                      (now() at time zone coalesce(pu.timezone, 'UTC'))::date
           )

      -- Time window: is it the right hour in the user's local timezone?
      and (
            (   r.frequency_id = 'one_hour_before'
            and extract(hour from (now() at time zone coalesce(pu.timezone, 'UTC'))) = 23
            )
            or
            (   r.frequency_id <> 'one_hour_before'
            and extract(hour from (now() at time zone coalesce(pu.timezone, 'UTC')))
                = extract(hour from r.reminder_time)
            )
      );
end;
$$;

comment on function public.get_due_reminders() is
    'Returns reminders that are due to be sent right now. Called by the ASP.NET '
    'ReminderWorker every 30 minutes. Filters by: active reminders on active PACTs, '
    'plan entitlement, not yet sent today (user''s local date), and time-window match.';
