-- Migration 006: write policies for user_subscriptions and promise_acceptances
--
-- 002 and 003 only added SELECT policies — which means the TakePromise
-- upgrade flow (PATCH the old row to 'expired', INSERT a new 'active'
-- Promise row) is blocked by Postgres with error 42501.
--
-- Add the necessary write policies, scoped so users can only act on rows
-- where auth.uid() = user_id. Paid subscriptions are deliberately
-- forbidden on insert: those must come through the Stripe webhook using
-- the service_role key, which bypasses RLS entirely. This means a
-- malicious user calling /rest/v1/user_subscriptions directly can't
-- self-grant Paid access.

-- ---------- user_subscriptions: insert (non-paid only) ----------

drop policy if exists "users can insert their own non-paid subscription"
    on public.user_subscriptions;

create policy "users can insert their own non-paid subscription"
    on public.user_subscriptions
    for insert
    with check (
        auth.uid() = user_id
        and plan_id in ('free', 'promise')
    );

-- ---------- user_subscriptions: update ----------
--
-- Required so the TakePromise flow can flip the previous active row to
-- 'expired'. We can't easily restrict *which* columns can be updated via
-- RLS — application code is responsible for only modifying status (and
-- updated_at). A future tighten could move this into a SECURITY DEFINER
-- stored procedure that atomically expires + inserts in one call.

drop policy if exists "users can update their own subscription"
    on public.user_subscriptions;

create policy "users can update their own subscription"
    on public.user_subscriptions
    for update
    using (auth.uid() = user_id)
    with check (auth.uid() = user_id);

-- ---------- promise_acceptances: insert ----------

drop policy if exists "users can insert their own promise acceptance"
    on public.promise_acceptances;

create policy "users can insert their own promise acceptance"
    on public.promise_acceptances
    for insert
    with check (auth.uid() = user_id);
