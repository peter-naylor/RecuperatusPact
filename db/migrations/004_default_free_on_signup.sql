-- Migration 004: default-to-free on signup
--
-- A trigger on auth.users insertion writes a 'free' subscription row for the
-- new user automatically. This keeps every user with exactly one active
-- subscription from the moment their auth record exists.
--
-- Upgrade flows (Promise, Paid) then *update* this row in-place via the
-- application code rather than racing with the trigger.

create or replace function public.handle_new_user_subscription()
returns trigger
language plpgsql
security definer
set search_path = public
as $$
begin
    insert into public.user_subscriptions
        (user_id, plan_id, status, started_at, source)
    values
        (new.id, 'free', 'active', now(), 'self_signup')
    on conflict do nothing;

    return new;
end;
$$;

drop trigger if exists on_auth_user_created_create_subscription on auth.users;

create trigger on_auth_user_created_create_subscription
    after insert on auth.users
    for each row
    execute function public.handle_new_user_subscription();

comment on function public.handle_new_user_subscription() is
    'Default every new signup to the free plan. Promise/Paid upgrade in app code.';
