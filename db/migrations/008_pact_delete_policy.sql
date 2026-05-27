-- Migration 008: defensive DELETE policy on pacts
--
-- Hard-delete needs a DELETE RLS policy if RLS is enabled on pacts.
-- Pacts had no application-level DELETE path before this, so the
-- policy may not exist. This migration is idempotent and harmless if
-- RLS isn't actually enabled.
--
-- The existing cascades (CASCADE from public.users → pacts → pact_entries,
-- accountability_partners) take care of dependent rows automatically when
-- the pact row goes.

drop policy if exists "users can delete their own pacts"
    on public.pacts;

create policy "users can delete their own pacts"
    on public.pacts
    for delete
    using (auth.uid() = user_id);
