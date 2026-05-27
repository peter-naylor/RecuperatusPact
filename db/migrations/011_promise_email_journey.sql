-- Migration 011: Promise email journey
--
-- Sends check-in emails to users on the Promise plan at five milestones:
--   day 7  — encouragement: "one week in"
--   day 21 — encouragement: "three weeks strong, habits are forming"
--   day 30 — reflection: "one month in"
--   day 60 — motivation: "the home stretch begins"
--   day 89 — heads-up: "your Promise expires tomorrow"
--
-- Architecture:
--   1. This migration creates an `email_journey_sends` queue table and a
--      SECURITY DEFINER function that populates it.
--   2. A pg_cron job runs the function daily at 03:15 UTC (after the
--      02:00 expiry job so expired subs don't get queued).
--   3. The ASP.NET app's JourneyEmailWorker polls the pending rows every
--      30 minutes and dispatches emails via the Resend API, then marks
--      each row sent or failed.
--
-- This split keeps email HTML/logic in C# (where it's easy to edit and
-- test) while using Postgres as the durable queue so no sends are lost
-- if the app restarts.

-- ---- 1. The queue table ---------------------------------------------------

create table if not exists public.email_journey_sends (
    id            uuid        primary key default gen_random_uuid(),
    user_id       uuid        not null references auth.users(id) on delete cascade,
    user_email    text        not null,
    display_name  text        not null default '',
    journey_id    text        not null default 'promise_90',
    step_id       text        not null,
        -- 'day_07' | 'day_21' | 'day_30' | 'day_60' | 'day_89'
    status        text        not null default 'pending'
                              check (status in ('pending', 'sent', 'failed')),
    scheduled_for timestamptz not null,   -- started_at + offset
    sent_at       timestamptz,
    error         text,
    created_at    timestamptz not null default now(),

    -- idempotency: one row per user × journey × step
    unique (user_id, journey_id, step_id)
);

comment on table public.email_journey_sends is
    'Durable queue for Promise-plan journey emails. Populated by pg_cron; '
    'drained by JourneyEmailWorker in the ASP.NET app.';

-- No user-facing reads needed; service role only.
alter table public.email_journey_sends enable row level security;

-- Optional index: the worker fetches by status.
create index if not exists email_journey_sends_pending_idx
    on public.email_journey_sends (status)
    where status = 'pending';

-- ---- 2. The queue function ------------------------------------------------

create or replace function public.queue_promise_journey_emails()
returns void
language plpgsql
security definer
set search_path = public
as $$
declare
    -- Day offsets for the five steps, in ascending order.
    step_days int[]  := array[7, 21, 30, 60, 89];
    step_day  int;
    sub       record;
begin
    -- Iterate over every currently-active Promise subscription.
    for sub in
        select
            us.user_id,
            us.started_at,
            au.email                                                    as user_email,
            coalesce(au.raw_user_meta_data->>'display_name', au.email)  as display_name
        from   public.user_subscriptions us
        join   auth.users au on au.id = us.user_id
        where  us.status  = 'active'
          and  us.plan_id = 'promise'
    loop
        foreach step_day in array step_days loop
            -- Only queue steps whose send-date has arrived.
            if (sub.started_at + (step_day || ' days')::interval) <= now() then
                insert into public.email_journey_sends
                    (user_id, user_email, display_name,
                     journey_id, step_id, scheduled_for)
                values
                    (sub.user_id,
                     sub.user_email,
                     sub.display_name,
                     'promise_90',
                     'day_' || lpad(step_day::text, 2, '0'),
                     sub.started_at + (step_day || ' days')::interval)
                -- The unique constraint makes this a no-op for already-queued steps,
                -- whether they're pending, sent, or failed (we don't retry failures
                -- automatically — an admin can flip status back to 'pending' manually).
                on conflict (user_id, journey_id, step_id) do nothing;
            end if;
        end loop;
    end loop;
end;
$$;

comment on function public.queue_promise_journey_emails() is
    'Inserts pending email_journey_sends rows for every active Promise user '
    'whose day-offset has been reached. Called daily by pg_cron at 03:15 UTC. '
    'The ASP.NET JourneyEmailWorker dispatches the queued sends.';

-- ---- 3. Schedule the daily job -------------------------------------------

select cron.unschedule('queue-promise-journey-emails')
where  exists (
    select 1 from cron.job where jobname = 'queue-promise-journey-emails'
);

select cron.schedule(
    'queue-promise-journey-emails',                     -- job name
    '15 3 * * *',                                       -- 03:15 UTC daily
    'select public.queue_promise_journey_emails();'
);
