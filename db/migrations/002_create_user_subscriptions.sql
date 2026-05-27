-- Migration 002: user_subscriptions
--
-- One row per subscription period. A user has at most one with status = 'active'
-- at any moment. Transitions (promise -> free at day 90, free -> paid, etc.)
-- flip the previous row to 'expired' / 'cancelled' and insert a new row.
--
-- Why a separate table rather than columns on users:
--   - We need to know "promise expires this week" for the day-75 email.
--   - We want historical data for analytics ("how many users converted?").
--   - Stripe sync becomes a clean upsert against this table.

create table if not exists public.user_subscriptions (
    id                     uuid primary key default gen_random_uuid(),
    user_id                uuid not null references auth.users(id) on delete cascade,
    plan_id                text not null references public.plans(id),
    status                 text not null check (status in ('active','expired','cancelled')),
    started_at             timestamptz not null default now(),
    expires_at             timestamptz,             -- null for free / open-ended paid
    source                 text not null check (source in ('self_signup','promise','stripe','admin','migration')),
    stripe_subscription_id text,
    notes                  text,
    created_at             timestamptz not null default now(),
    updated_at             timestamptz not null default now()
);

comment on table public.user_subscriptions is
    'Subscription periods per user. One ''active'' row at a time; historic rows kept.';

-- Lookup helper indexes.
create index if not exists user_subscriptions_user_id_idx
    on public.user_subscriptions (user_id);

create index if not exists user_subscriptions_user_active_idx
    on public.user_subscriptions (user_id)
    where status = 'active';

create index if not exists user_subscriptions_expiring_idx
    on public.user_subscriptions (expires_at)
    where status = 'active' and expires_at is not null;

-- Enforce "at most one active subscription per user" at the DB level
-- so an upgrade flow can't accidentally leave two rows active.
create unique index if not exists user_subscriptions_one_active_per_user
    on public.user_subscriptions (user_id)
    where status = 'active';

-- RLS: each user can read their own subscription; the service role manages writes.
alter table public.user_subscriptions enable row level security;

drop policy if exists "users can read their own subscription"
    on public.user_subscriptions;

create policy "users can read their own subscription"
    on public.user_subscriptions
    for select
    using (auth.uid() = user_id);
