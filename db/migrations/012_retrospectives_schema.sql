-- Migration 012: retrospectives table — add grade and context, drop scheduling columns
--
-- The retrospectives table already exists in Supabase with columns:
--   id, pact_id, user_id, went_well, went_poorly, next_actions,
--   scheduled_date, completed_date, created_at
--
-- Changes:
--   + grade    text NOT NULL check ('+' or '-') — required top-level summary
--   + context  text NOT NULL default 'end_of_pact' — future-proofs for
--              regular-interval retrospectives (day_30, day_60, manual etc.)
--   + updated_at timestamptz — consistent with other tables
--   - scheduled_date  — dropped; no scheduling UI planned
--   - completed_date  — dropped; completion is inferred from pact.completed_at
--
-- went_well, went_poorly, next_actions remain optional (nullable).
-- grade is the only required field beyond the FK columns.
--
-- Safe to run on an empty table (no data migration needed).

-- ---- 1. Add new columns ---------------------------------------------------

alter table public.retrospectives
    add column if not exists grade text
        not null default '+'
        check (grade in ('+', '-'));

-- Remove the default immediately after adding so future inserts must be
-- explicit — the default was only needed to satisfy NOT NULL during the ALTER.
alter table public.retrospectives
    alter column grade drop default;

alter table public.retrospectives
    add column if not exists context text
        not null default 'end_of_pact';

alter table public.retrospectives
    add column if not exists updated_at timestamptz
        not null default now();

-- ---- 2. Drop scheduling columns ------------------------------------------

alter table public.retrospectives
    drop column if exists scheduled_date;

alter table public.retrospectives
    drop column if exists completed_date;

-- ---- 3. RLS ---------------------------------------------------------------
--
-- Users can read and write their own retrospectives only.

alter table public.retrospectives enable row level security;

drop policy if exists "users can read their own retrospectives"
    on public.retrospectives;

create policy "users can read their own retrospectives"
    on public.retrospectives
    for select
    using (auth.uid() = user_id);

drop policy if exists "users can insert their own retrospectives"
    on public.retrospectives;

create policy "users can insert their own retrospectives"
    on public.retrospectives
    for insert
    with check (auth.uid() = user_id);

drop policy if exists "users can update their own retrospectives"
    on public.retrospectives;

create policy "users can update their own retrospectives"
    on public.retrospectives
    for update
    using  (auth.uid() = user_id)
    with check (auth.uid() = user_id);

-- ---- 4. Index -------------------------------------------------------------

create index if not exists retrospectives_pact_id_idx
    on public.retrospectives (pact_id);

comment on table public.retrospectives is
    'One retrospective per PACT per context. grade is required (+/-); '
    'went_well, went_poorly, next_actions are optional free-text prompts. '
    'context defaults to end_of_pact; future values: day_30, day_60, manual.';
