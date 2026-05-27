-- Migration 017: Add cancellation tracking columns to user_subscriptions
-- These allow the app to show "your plan ends on <date>" without
-- querying the Stripe API on every page load.
--
-- cancel_at_period_end  — mirrors the Stripe subscription flag set when the
--                         user requests cancellation via the Settings page.
-- current_period_end    — the billing period end timestamp, synced from Stripe
--                         when the subscription is created/updated and on
--                         the customer.subscription.updated webhook.
--
-- The existing customer.subscription.deleted webhook already handles the
-- actual downgrade to Free when the period ends; these columns are purely
-- informational / display helpers.

alter table public.user_subscriptions
    add column if not exists cancel_at_period_end boolean not null default false,
    add column if not exists current_period_end   timestamptz;

comment on column public.user_subscriptions.cancel_at_period_end is
    'True when the user has requested cancellation; access continues until current_period_end.';
comment on column public.user_subscriptions.current_period_end is
    'Billing period end timestamp synced from Stripe. Used to display "access until <date>" messaging.';
