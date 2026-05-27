-- Migration 001: plans lookup table
--
-- Three pricing tiers stored as data, with feature limits as columns.
-- Application code reads entitlements off whichever plan the user is currently on,
-- so limits can be tuned without a code deploy.
--
-- NULL on max_* columns means "no limit" / unlimited.

create table if not exists public.plans (
    id                    text primary key,
    display_name          text not null,
    description           text,
    price_monthly_cents   integer not null default 0,
    max_active_pacts      integer,           -- null = unlimited
    max_partners_per_pact integer,           -- null = unlimited
    allow_retrospectives  boolean not null default false,
    allow_reminders       boolean not null default false,
    full_reports          boolean not null default false,
    is_active             boolean not null default true,
    sort_order            integer not null default 0,
    created_at            timestamptz not null default now(),
    updated_at            timestamptz not null default now()
);

comment on table public.plans is
    'Pricing tiers. Feature limits live as columns so we can tune without deploys.';

-- Seed the three current tiers.
insert into public.plans
    (id, display_name, description, price_monthly_cents,
     max_active_pacts, max_partners_per_pact,
     allow_retrospectives, allow_reminders, full_reports,
     is_active, sort_order)
values
    ('free',    'Free',         'Try Recuperatus PACT with no commitment.',
        0,    2,    1,    false, false, false, true, 1),
    ('promise', 'PACT Promise', 'Full access for 3 months in exchange for the PACT Promise commitments.',
        0,    null, null, true,  true,  true,  true, 2),
    ('paid',    'Paid',         'Full access, ongoing. Cancel anytime.',
        900,  null, null, true,  true,  true,  true, 3)
on conflict (id) do nothing;
