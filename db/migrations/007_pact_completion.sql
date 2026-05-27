-- Migration 007: support Complete PACT lifecycle
--
-- Adds a completed_at timestamp to pacts so we can:
--   1. Show "completed 12 May 2026" on the Completed tab.
--   2. Implement the 24-hour "Reopen this PACT" affordance — undo for users
--      who hit Mark Complete by accident.
--
-- Also defensively creates an UPDATE RLS policy on pacts. Pacts had no
-- application-level UPDATE path before (CreatePact INSERTs, dashboard
-- SELECTs, pact_entries is separate) so RLS may or may not have an UPDATE
-- policy in place. The policy is idempotent and harmless if RLS isn't
-- enabled on the table.

alter table public.pacts
    add column if not exists completed_at timestamptz;

comment on column public.pacts.completed_at is
    'Set when status_id flips to ''completed''. NULL while active. Used for the 24-hour reopen affordance.';

drop policy if exists "users can update their own pacts"
    on public.pacts;

create policy "users can update their own pacts"
    on public.pacts
    for update
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);
