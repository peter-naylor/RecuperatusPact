-- Migration 009: per-user timezone
--
-- Adds a timezone column to public.users so dates can be rendered in each
-- user's local time. Until now everything was hardcoded to NZ; this is the
-- groundwork for opening the beta to international users.
--
-- Storage uses IANA names ('Pacific/Auckland', 'America/New_York') rather
-- than POSIX offsets — we need DST to handle correctly. .NET 8 accepts
-- IANA names natively via ICU.

alter table public.users
    add column if not exists timezone text not null default 'Pacific/Auckland';

comment on column public.users.timezone is
    'IANA timezone identifier. Used by the app to render dates in the user''s local time. Default Pacific/Auckland for existing beta users; new signups capture browser-detected zone at register.';

-- Defensive UPDATE policy so users can change their own timezone via the
-- /settings page. Idempotent / harmless if RLS isn't enabled.

drop policy if exists "users can update their own profile"
    on public.users;

create policy "users can update their own profile"
    on public.users
    for update
    using (auth.uid() = id)
    with check (auth.uid() = id);
