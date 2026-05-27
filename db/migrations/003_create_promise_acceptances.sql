-- Migration 003: promise_acceptances
--
-- Audit trail of who accepted the PACT Promise commitments, when, and which
-- version of the wording. Separate from user_subscriptions because:
--   - The Promise is a one-time behavioural commitment, not a billing fact.
--   - A user could accept the Promise more than once over their lifetime.
--   - We want to keep the legal record of the exact text agreed to, so
--     promise_version lets the commitments evolve without losing history.

create table if not exists public.promise_acceptances (
    id              uuid primary key default gen_random_uuid(),
    user_id         uuid not null references auth.users(id) on delete cascade,
    accepted_at     timestamptz not null default now(),
    promise_version integer not null default 1,
    user_agent      text,
    ip_address      inet
);

comment on table public.promise_acceptances is
    'Record of each user''s acceptance of the five PACT Promise commitments.';

create index if not exists promise_acceptances_user_idx
    on public.promise_acceptances (user_id);

alter table public.promise_acceptances enable row level security;

drop policy if exists "users can read their own promise acceptances"
    on public.promise_acceptances;

create policy "users can read their own promise acceptances"
    on public.promise_acceptances
    for select
    using (auth.uid() = user_id);
