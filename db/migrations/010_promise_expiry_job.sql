-- Migration 010: daily Promise-expiry job
--
-- When a Promise subscription's expires_at passes, two things need to happen:
--   1. The active Promise row flips to 'expired'.
--   2. A fresh 'free' row is inserted so the user still has an active plan.
--
-- The entitlements service already fails-closed on past-expiry rows (treats
-- them as Free), so this job is primarily a tidiness and observability concern
-- rather than a security gate. That said, running it keeps user_subscriptions
-- accurate and makes the Promise email journey (coming soon) straightforward
-- to build against.
--
-- Approach: a SECURITY DEFINER function that atomically handles the transition,
-- called by a pg_cron job that runs once per day.
--
-- Prerequisites: pg_cron must be enabled in your Supabase project.
--   Enable it at: Supabase dashboard → Database → Extensions → pg_cron

-- ---- 1. The expiry function -----------------------------------------------

create or replace function public.expire_promise_subscriptions()
returns void
language plpgsql
security definer
set search_path = public
as $$
declare
    sub record;
begin
    -- Find every active Promise subscription whose expiry has passed.
    for sub in
        select id, user_id
        from   public.user_subscriptions
        where  status    = 'active'
          and  plan_id   = 'promise'
          and  expires_at < now()
    loop
        -- Flip the Promise row to expired.
        update public.user_subscriptions
        set    status     = 'expired',
               updated_at = now()
        where  id = sub.id;

        -- Insert a fresh free row so the user always has an active subscription.
        -- on conflict do nothing guards against the edge case where a concurrent
        -- upgrade (e.g. the user just paid) already inserted an active row.
        insert into public.user_subscriptions
            (user_id, plan_id, status, started_at, source, notes)
        values
            (sub.user_id, 'free', 'active', now(), 'self_signup',
             'Auto-inserted after Promise expiry by expire_promise_subscriptions()')
        on conflict do nothing;

    end loop;
end;
$$;

comment on function public.expire_promise_subscriptions() is
    'Flips past-expiry Promise subscriptions to expired and restores a free row. '
    'Called daily by pg_cron.';

-- ---- 2. Schedule the daily job --------------------------------------------
--
-- Runs at 02:00 UTC every day — quiet period, low traffic.
-- If a job with this name already exists (e.g. re-running the migration),
-- cron.unschedule removes it first so the schedule stays correct.

select cron.unschedule('expire-promise-subscriptions')
where  exists (
    select 1 from cron.job where jobname = 'expire-promise-subscriptions'
);

select cron.schedule(
    'expire-promise-subscriptions',         -- job name
    '0 2 * * *',                            -- daily at 02:00 UTC
    'select public.expire_promise_subscriptions();'
);
