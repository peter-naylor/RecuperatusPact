-- Migration 016: enforce unique display names (case-insensitive)
--
-- display_name is a required field captured at signup and shown to
-- accountability partners and on public PACT pages. Two users sharing
-- the same name (ignoring case) would be confusing, so we enforce
-- uniqueness now while the beta is small and no duplicates exist.
--
-- We use a partial expression index on lower(display_name) rather than
-- a plain UNIQUE constraint so that "Peter" and "peter" are treated as
-- the same name. A plain constraint would allow both, since Postgres
-- column UNIQUE is case-sensitive.
--
-- The index will also back /u/{display_name} profile URLs if we add
-- them later — the slug lookup can hit this index directly.
--
-- Pre-flight: verify there are no existing duplicates before running:
--   select lower(display_name), count(*)
--   from public.users
--   group by lower(display_name)
--   having count(*) > 1;
-- Expected result: zero rows.

create unique index if not exists users_display_name_ci_unique
    on public.users (lower(display_name));

comment on index public.users_display_name_ci_unique is
    'Case-insensitive unique constraint on display_name. Prevents two users '
    'sharing the same name (e.g. ''Peter'' and ''peter'' conflict). Added in '
    'migration 016 while the beta user count is small.';
