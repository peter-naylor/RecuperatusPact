-- Migration 013: unique constraint on retrospectives (pact_id, user_id, context)
--
-- Required for the upsert in Pact.cshtml.cs to work correctly.
-- Supabase PostgREST's on_conflict= parameter only works when a matching
-- unique constraint exists on the table; without it the POST falls back to
-- a plain INSERT and a second save attempt returns a 409 duplicate-key error.
--
-- One user can have at most one retrospective per PACT per context value
-- (e.g. one 'end_of_pact' retro per PACT). Future context values such as
-- 'day_30' or 'day_60' would get their own rows under the same constraint.

alter table public.retrospectives
    add constraint retrospectives_pact_user_context_key
    unique (pact_id, user_id, context);
