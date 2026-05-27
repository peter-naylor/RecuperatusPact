# Database migrations

SQL files that define the Recuperatus PACT pricing/entitlement schema, in run order.

## How to run

Paste each file into the Supabase SQL editor in numeric order (001 → 005) and run it. Each file is idempotent — re-running it is safe.

If you have multiple environments (dev, staging, prod) keep them in step. Always run a migration in dev first.

## Files

| # | File | What it does |
|---|------|--------------|
| 001 | `001_create_plans.sql` | Creates the `plans` lookup table and seeds Free / Promise / Paid. |
| 002 | `002_create_user_subscriptions.sql` | Creates `user_subscriptions` with a partial unique index enforcing one active row per user. |
| 003 | `003_create_promise_acceptances.sql` | Creates `promise_acceptances` for the legal record of who agreed to which version of the commitments. |
| 004 | `004_default_free_on_signup.sql` | Trigger on `auth.users` insert that auto-creates a `free` subscription. Run BEFORE 005. |
| 005 | `005_grandfather_existing_users.sql` | One-shot: gives every existing user a `paid` subscription, indefinite. |
| 006 | `006_subscription_write_policies.sql` | RLS INSERT/UPDATE policies so the TakePromise upgrade flow can write its own rows. Restricts user inserts to `free` / `promise`; Paid must come through the Stripe webhook. |
| 007 | `007_pact_completion.sql` | Adds `completed_at` to `pacts` and a defensive UPDATE RLS policy so users can mark their own PACTs complete and reopen them. |
| 008 | `008_pact_delete_policy.sql` | Defensive DELETE RLS policy on `pacts` so users can hard-delete their own PACTs. Existing FK cascades handle dependents. |
| 009 | `009_per_user_timezone.sql` | Adds `timezone` column to `public.users` (default `Pacific/Auckland`) + UPDATE RLS policy so users can save their own timezone via /settings. |

## After running 005

Verify with:

```sql
select plan_id, status, count(*)
  from user_subscriptions
 group by plan_id, status;
```

You should see every existing user on `paid / active` and no orphan rows.

## Adding new migrations

Use the next number in sequence. Keep each file self-contained, idempotent where possible (`create table if not exists`, `on conflict do nothing`), and add a short top-of-file comment explaining the *why*.
