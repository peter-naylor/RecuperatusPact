-- Migration 015: add signup_source column to public.users
--
-- Stores the ?source= query parameter from the registration URL so we can
-- track which channel each beta user came from (linkedin, reddit, email,
-- direct, etc.).  The column is nullable — existing users and anyone who
-- arrives without a source parameter simply get NULL.
--
-- No RLS changes required: the existing policy already lets each user
-- read/write their own row, and writes here come from the service-role
-- key used by the registration page handler (same pattern as timezone).

alter table public.users
    add column if not exists signup_source text;

comment on column public.users.signup_source is
    'Referral channel recorded at signup from the ?source= query parameter '
    '(e.g. linkedin, reddit, email, direct). NULL for users who arrived '
    'without a source parameter.';
