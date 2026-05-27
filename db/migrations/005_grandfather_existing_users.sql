-- Migration 005: grandfather existing beta users onto Paid (indefinite)
--
-- Run AFTER 001-004. Gives every existing auth.users row a 'paid' subscription
-- with no expiry, so the launch of plan enforcement doesn't surprise anyone.
-- Source = 'migration' so we can identify these later if needed (e.g. when
-- Stripe is wired up and we want to ask them to add a payment method without
-- breaking their access).

-- Safety: only acts on users who don't already have an active subscription.
-- The trigger in 004 will have created 'free' rows for any auth.users created
-- after migration 004 was applied; for users that pre-date the trigger, this
-- inserts a 'paid' row directly. For users where 004 already inserted 'free',
-- we'd want them on Paid instead -- so we update those rows in place.

-- Step 1: upgrade existing 'free' rows from the trigger to 'paid'.
update public.user_subscriptions
   set plan_id    = 'paid',
       source     = 'migration',
       notes      = 'Grandfathered beta user; indefinite access pending Stripe.',
       updated_at = now()
 where status = 'active'
   and plan_id = 'free'
   and source = 'self_signup';

-- Step 2: insert 'paid' rows for any pre-existing auth.users that somehow
-- don't have any subscription row at all (e.g. created before migration 004).
insert into public.user_subscriptions
    (user_id, plan_id, status, started_at, source, notes)
select  u.id,
        'paid',
        'active',
        now(),
        'migration',
        'Grandfathered beta user; indefinite access pending Stripe.'
  from  auth.users u
 where  not exists (
            select 1
              from public.user_subscriptions s
             where s.user_id = u.id
               and s.status = 'active'
        );
