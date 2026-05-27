# Recuperatus PACT — Backlog

Things we know we want to build or fix but haven't yet. Group by area; add
new items at the top of the relevant section. Each entry should include
*why* it matters, any *open questions* worth thinking about before picking
it up, and *notes* on related decisions already taken.

When something here gets built, move it to a short "Done — recent" section
at the bottom (or just delete it; commits are the audit trail).

---

## Done — recent

- **Paid plan cancellation** — "Cancel subscription" button on `/settings`, visible only to Paid users. Two-step confirmation shows the period-end date before confirming. Calls Stripe `SubscriptionService.UpdateAsync` with `CancelAtPeriodEnd = true` so the user keeps full access until the billing period ends, then the existing `customer.subscription.deleted` webhook handles the automatic downgrade to Free. `cancel_at_period_end` and `current_period_end` columns added to `user_subscriptions` (migration 017). `EntitlementsService` now loads and exposes these fields plus `StripeSubscriptionId`. Dashboard shows a subtle amber banner when cancellation is scheduled with the access-until date and a link to Settings.
- **Public PACT share page** — `/p/{id}` Razor Page, no auth required. Uses service role key to fetch the pact and owner display_name + timezone. Shows title, attribute, frequency, stats (days done, completion %, best streak, current streak). Graceful "no longer available" message if visibility changes back to private or PACT is deleted. Share bar with copy button added to `/pact/{id}` detail page when visibility = public. Open Graph meta tags added for social sharing previews.
- **Unique display names (case-insensitive)** — migration 016 adds `users_display_name_ci_unique` expression index on `lower(display_name)`. Register page now surfaces "That display name is already taken" instead of a raw Postgres error. Settings page has a code comment flagging the constraint ready for when display_name editing is added.
- **Referral source tracking** — `?source=linkedin/reddit/email/direct` on the register URL. Source sanitised server-side, stored in auth metadata and in `public.users.signup_source` column (migration 015). Hidden field survives POST; JS also reads the param from the URL as a fallback. Query `public.users` grouped by `signup_source` in Supabase for reporting.
- **IP-based signup rate limit** — in-app `RegistrationRateLimiter` singleton; 5 attempts per IP per hour, 1-hour block. Uses CF-Connecting-IP header so real client IP is seen behind Cloudflare.
- **Disposable email domain blocklist** — `DisposableEmailBlocklist` singleton; ~90 known throwaway domains blocked at registration before calling Supabase Auth.
- **Retrospectives + PACT detail page** — `/pact/{id}` page with completion stats and retrospective form (grade +/-, went_well, went_poorly, next_actions). Schema updated via migration 012. Linked from dashboard completed tab. Gated behind `allow_retrospectives` entitlement.
- **Reminders** — per-PACT scheduled email reminders. Three frequency modes: daily (at chosen time), on_scheduled_days (daily until period target met), one_hour_before (11pm catch-all). Config UI on `/pact/{id}` for active PACTs. `ReminderWorker` polls every 30 min, calls `get_due_reminders()` SQL function for timezone-aware window matching, deduplicates via `reminder_sends` table. Migration 014 adds RLS, unique constraint, and the dedup table. Gated behind `allow_reminders` entitlement.
- **Cloudflare Turnstile on /register** — managed invisible CAPTCHA fully live. Code wired up, Cloudflare widget created, production keys in appsettings.json. Fails open on Cloudflare outage so legitimate signups are never blocked.
- **Promise email journey** — five check-in emails at days 7, 21, 30, 60, 89; pg_cron queues into `email_journey_sends`; `JourneyEmailWorker` BackgroundService dispatches via Resend every 30 min. Cadence chosen: 7/21/30/60/89 (implementation reality vs marketing page 1/7/30/75/90 — marketing page is a "what to expect" summary, not a contract).
- **Stripe checkout for Paid tier** — full checkout flow, webhook handler, dashboard upgrade banner
- **Daily Promise-expiry job** — pg_cron function flips expired Promise rows and restores free tier
- **Dashboard cap warning** — inline nudge next to New PACT button when free user is at limit
- **Honeypot field on Register** — silent bot rejection
- **Velocity check on /take-promise** — soft block for submissions under 10 seconds
- **Global timezone support** — per-user IANA timezone, /settings page, UserClock service

---

## Billing & subscriptions

### ~~Paid plan cancellation~~ ✅ Done
- Settings page cancel flow with two-step confirmation and period-end date display.
- `cancel_at_period_end: true` Stripe pattern — access continues until period end.
- Migration 017 adds `cancel_at_period_end` + `current_period_end` to `user_subscriptions`.
- Dashboard amber banner when cancellation is scheduled.

### ~~Stripe checkout for Paid tier~~ ✅ Done
### ~~Daily Promise-expiry job~~ ✅ Done
### ~~Promise plan email journey~~ ✅ Done

### Inactivity emails to users
- **Why:** a user who goes quiet for several days is at high risk of
  abandoning their PACT entirely. A timely nudge — warm, not guilt-laden
  — can re-engage them before the habit breaks completely.
- **Definition of inactivity:** no `pact_completions` recorded for a
  given PACT within a configurable window (e.g. 3 days for a daily PACT,
  7 days for a weekly one). The window should probably be relative to the
  PACT's frequency rather than a fixed number of days.
- **Open questions:**
  - How many nudges before we stop? Sending more than 2–3 per PACT
    without a response becomes noise. Consider a cap (e.g. max 3 per
    PACT, 30-day cooldown after the last one).
  - Tone: "we noticed you haven't logged lately" risks feeling
    surveillance-y. Better framing: "your PACT is waiting for you" or
    "it's not too late to log yesterday's session."
  - Should inactivity emails be suppressible per-user (opt-out)? Likely
    yes once the Reminders feature (below) exists — unify the preference
    there.
- **Needs:**
  - A query that identifies PACTs with no recent completions relative to
    their frequency setting.
  - A send-deduplication mechanism (same shape as `email_journey_sends` —
    could be the same table with a different `journey_id`, or a separate
    `inactivity_email_sends` table with a cooldown timestamp).
  - An email template (one or two variants: first nudge vs. follow-up).
  - Integration with the existing `JourneyEmailWorker` or a parallel
    worker following the same pattern.

### Partner encouragement — in-app reactions and messages
- **Why:** accountability partners are currently passive observers. They can
  see a PACT's progress but have no way to respond to it inside the app —
  all the emotional payoff of having a partner happens outside the product
  via text or WhatsApp. Bringing that interaction in-app closes the social
  loop, makes reactions contextual (tied to real check-in data the partner
  can see), and creates a persistent record of support the owner can look
  back on. It also gives partners a reason to open the app regularly, which
  matters for retention on both sides of the relationship.
- **The core moment:** when someone marks a day complete, that's the
  highest-value moment for a partner to react. A quick reaction arriving
  at that moment reinforces the behaviour immediately; one that arrives
  two days later is much weaker.
- **Proposed v1 scope (in-app only — no outbound emails for reactions):**
  1. Partner view of a PACT — a clean read-only view of recent check-ins,
     current streak, and any reactions already left. Partners can already
     see PACTs on their dashboard; this refines that into a proper
     accountability view.
  2. "Send encouragement" action — one tap for a quick reaction
     (👍 / 🔥 / 💪), with an optional short free-text message. Keep it
     short: reactions should feel light and frequent, messages occasional
     and personal. No email notifications at this stage — everything stays
     in-app so it's elegant rather than spammy.
  3. PACT owner sees reactions on their PACT detail page — a small feed of
     recent reactions beneath the check-in history, showing who reacted and
     when. Subtle, not the focus of the page.
  4. A visual indicator on the dashboard (e.g. a small dot or count on the
     PACT card) when new reactions are waiting — so the owner knows to look
     without needing a notification.
- **Schema sketch:**
  - New table `partner_reactions`: `id`, `pact_id`, `partner_user_id`,
    `pact_entry_id` (nullable — reactions can attach to a specific check-in
    or be general), `reaction_type` (enum: thumbs_up, fire, muscle),
    `message` (text, nullable, short), `created_at`, `seen_at` (nullable —
    marks when the owner has viewed it, drives the unread indicator).
  - RLS: partners can insert rows for PACTs they're an accepted partner on;
    owners can read rows for their own PACTs.
- **Open questions:**
  - **Unregistered partners:** people who received an invite email but
    haven't created an account can't react in-app. Do we block reactions
    for unregistered partners entirely (v1 simplicity), or add a lightweight
    "react via magic link" path (much more complex)? Probably block for v1
    and note it as a gap.
  - **Reaction vs. message volume:** should there be a rate limit on
    reactions (e.g. one per check-in per partner) to stop the feed getting
    noisy? Or is unlimited fine given how small the partner counts are?
  - **Seen / unseen state:** a dot on the dashboard card is simple, but
    do we also want a dedicated notifications area, or keep it purely
    on the PACT detail page for now?
  - **Partner view scope:** should the partner see all historical check-ins
    or just the current period / last 7 days? Showing everything is
    richer but could be overwhelming for a long-running PACT.
  - **Future email layer:** when we do add partner emails (see item below),
    reactions could optionally trigger a brief digest ("your partner left
    3 reactions this week") rather than individual emails — but that
    decision can wait until in-app is live and we have usage data.
- **When to build:** after the beta cohort is active and using the
  accountability partner feature. Validate that partners are actually
  checking in on PACTs before investing in the reaction layer.

### Accountability-partner emails — inactivity alerts and success celebrations
- **Why:** accountability partners are the core social contract of the
  product. Right now they're passive observers; proactive emails make
  them active participants and dramatically increase the value of having
  a partner.
- **Two distinct triggers:**
  1. **Inactivity alert** — partner is notified when their person has
     been quiet for N days. Gives the partner a natural opening to reach
     out ("I got a note that you haven't logged this week — everything
     OK?"). Should feel like a caring heads-up, not a report card.
  2. **Success celebration** — partner is notified of a meaningful
     achievement: completing a full week streak, hitting a monthly target,
     reaching the 30-day or 90-day milestone, or crossing a personal
     best. The celebration email is arguably the more important of the
     two — positive reinforcement from a real person is far more powerful
     than anything the app can say directly.
- **Open questions:**
  - What counts as "celebration-worthy"? Options: every streak milestone
    (7, 14, 21, 30 days), completion of a calendar month at 100%, or
    the day-30 / day-60 / day-90 milestones (natural tie-in with the
    journey emails already built).
  - Does the partner get a single digest or individual event emails?
    Individual feels more timely; a digest avoids inbox noise if a user
    has multiple PACTs.
  - Must the user opt in to partner notifications, or opt out? Given
    the privacy angle, explicit opt-in per PACT is safer.
  - Partners may not be Recuperatus users (they receive invite emails
    today but don't have accounts). Celebration and inactivity emails
    to non-user partners need a different landing experience than
    the partner dashboard.
- **Needs:**
  - Partner email preference flag (opt-in/out) — probably on the
    `pact_partners` table or a new `partner_preferences` table.
  - A streak / milestone detection query (may already be partially
    available in the Reports logic — worth reusing).
  - Two email templates per trigger type: one sent to the user
    ("your partner has been notified of your achievement") and one
    to the partner ("great news about [user]'s PACT").
  - Queue + worker integration, same pattern as journey emails.

---

## Features promised on /pricing but not yet built

### ~~Retrospectives~~ ✅ Done
- PACT detail page built, retrospective form wired up.
- **Still to consider:** surfacing retrospective summary in Reports;
  prompting users to write a retrospective immediately after marking a
  PACT complete (currently requires navigating to View Details).

### ~~Reminders~~ ✅ Done
- v1 built: scheduled email reminders, per-PACT, three frequency modes
  (daily / on_scheduled_days / one_hour_before midnight).
- `on_scheduled_days` uses the simple logic: fire daily at the set time
  until the user has hit their period target, then stop until the next period.
- Config UI on `/pact/{id}` detail page, gated behind `allow_reminders`.

### Reminder channels beyond email
- **Why:** email is the right v1 channel, but many users live in WhatsApp,
  Messenger, or other platforms and would find a push notification or chat
  message far more actionable than an inbox item.
- **Options:** WhatsApp Business API (Meta), Facebook Messenger, SMS (Twilio),
  native push (PWA or future mobile app). All require the user to connect or
  verify an account/number.
- **When to pursue:** after beta feedback confirms reminders are a valued
  feature and users are asking for non-email channels. Don't pre-build
  infrastructure nobody has asked for yet.
- **Open questions:**
  - What does the opt-in / account-linking UX look like per channel?
  - Which channels have the highest overlap with the likely beta audience?
  - WhatsApp Business API has approval overhead and per-message costs at
    scale — worth modelling before committing.

### Beta user discount — reward for completing the beta
- **Why:** a thank-you to early users who stuck around and helped shape the
  product. Offered after the fact, not as a signup incentive, so it feels
  genuine rather than promotional.
- **Proposed mechanic:** users who complete the Promise (reach day 90) during
  the beta period receive a 50% discount on the Paid plan — either for the
  first 3 months or ongoing (decide when closer to launch).
- **How Stripe handles it:** create a coupon in the Stripe dashboard
  (percentage off, duration = repeating or once). Two delivery options:
  1. **Code-based** — email each qualifying user a coupon code to enter at
     checkout. Simple to implement, requires manual outreach.
  2. **Automatic** — detect beta completion criteria at checkout and apply
     the coupon to the `SessionCreateOptions` via `Discounts`. Better UX,
     needs a flag on the user (e.g. `is_beta_completer` column on
     `public.users` set by the Promise-expiry job) so the checkout page
     knows whether to apply it.
- **Open questions:**
  - Qualifying criteria: Promise completion only, or any beta user?
  - Discount duration: 3 months (trial bridge) or ongoing (loyalty reward)?
  - Delivery: code via email or automatic at checkout?
  - Time window: is the discount available indefinitely or only within
    N days of the beta closing?
- **When to build:** after beta closes and qualifying users are known.
  The Stripe coupon can be created any time; the app-side changes are small.

### Beta feedback: reminder preferences
- **Why:** the v1 reminder design (scheduled time, three frequency modes)
  was built without user data. Once beta users are active, it's worth
  asking directly: do you use reminders? What time? Would you prefer a
  different channel? Is the frequency control granular enough?
- **How:** a short in-app survey (one or two questions) shown to users who
  have a reminder configured, or a targeted email 3–4 weeks after launch.
- **What to look for:**
  - Are reminders being turned on or ignored?
  - What `frequency_id` do most users pick?
  - Any requests for day-of-week selection (commit to specific days rather
    than "any days until target is met")?

---

## Marketing

### ~~Referral source tracking via query parameter~~ ✅ Done
- **Why:** knowing which channel beta users came from (LinkedIn, Reddit,
  direct outreach, etc.) lets you measure which marketing efforts are
  working and where to focus next.
- **How:** append `?source=linkedin`, `?source=reddit`, `?source=email`
  etc. to the register URL in each campaign. On the Register page, read
  the `source` query parameter and store it against the user at signup.
- **Storage options:**
  1. **Supabase auth metadata** — store `source` in the `raw_user_meta_data`
     alongside `display_name` and `timezone` at the point of `Auth.SignUp`.
     Simple, no schema changes needed.
  2. **public.users column** — add a `signup_source` text column to
     `public.users`. Queryable directly without going through auth metadata.
     Recommended for easy reporting.
- **Implementation:**
  - `Register.cshtml.cs`: read `?source=` in `OnGetAsync`, persist in a
    hidden field, then include in signup metadata or a PATCH to public.users.
  - Pass the source through the form as a hidden field so it survives
    the POST even if the user takes time to fill in the form.
  - Sanitise the value — accept only known values (linkedin, reddit,
    email, direct, etc.) or just store whatever arrives (fine for internal
    analytics, no security risk).
- **Reporting:** once stored, a simple Supabase query groups signups by
  source — no external analytics tool needed during beta.

### ~~Update marketing website with beta offer~~ ✅ Done
- Beta banner added to Site.Master under the navbar (sitewide).
- Home page updated with beta messaging and "Join the beta" CTA.

### Update marketing website with beta offer
- **Why:** the marketing site at recuperatus.com should reflect that the
  beta is now open and invite visitors to sign up. Currently it makes no
  mention of the beta or the opportunity to get in early.
- **What to add:**
  - A prominent "Join the beta" call to action linking to /register
  - A short explanation of what being a beta user means (free access,
    direct influence on the product, feedback welcome)
  - Reference to the beta discount offer once that's finalised — or at
    minimum a "early users will be rewarded" hint without over-promising
  - Remove or update any "coming soon" language that's no longer accurate
    (Stripe checkout is live, reminders are live, retrospectives are live)
- **Open questions:**
  - Should the beta CTA be a banner across the top of the existing site,
    a new section, or a dedicated /beta landing page?
  - How long does the beta run — is there a closing date to communicate
    or is it open-ended until the 100-user cap is hit?
- **Note:** coordinate timing with the LinkedIn post and any other
  outreach so the site reflects what people will see when they click through.

---

## Globalisation

### Currency / locale for pricing display
- **Why:** Pricing page shows `$9 USD` everywhere. Most users won't be
  US-based; some will struggle to mentally convert.
- **Light fix:** keep prices in USD but show a small "≈ NZ$15 / month"
  hint based on the user's locale. Real fix: Stripe handles multi-currency
  natively and we can localise when checkout exists.

---

## Known bugs / tech debt

### Reports rate display when frequency > 1× period
- For "X× week" or "X× month" pacts where you over-achieve in a partial
  period, completion rate can exceed 100%.
- Functional, but worth a deliberate UI decision: cap at 100%, or show
  values above 100 as a positive signal?

### Move subscription upgrade into a SECURITY DEFINER function
- **Why:** the TakePromise flow currently makes two REST calls (PATCH old
  row to 'expired', INSERT new active Promise row) under user RLS policies.
  It works, but the application code is the only thing stopping someone
  from PATCHing their existing row to change `plan_id` directly to
  something they're not entitled to.
- **Better:** a Postgres function `request_promise_upgrade()` with
  `SECURITY DEFINER` that atomically expires the existing row and inserts
  the Promise row, with all the rules (no Paid self-grant, must currently
  be on Free, etc.) enforced inside the function rather than at the
  policy layer.
- Same shape works for other privileged transitions later (Stripe webhook
  could continue to use the service role, but cancellations / downgrades
  could move into similar functions).

### Stripe webhook handler — upsert on stripe_subscription_id
- **Why:** the webhook currently cancels the existing active row and inserts a
  new one on every Stripe event (`subscription.created`, `subscription.updated`,
  etc.). Stripe fires several events in quick succession after checkout, so a
  single signup can produce 2–3 paid rows for the same subscription ID. Only
  one is `active` at a time so it's not breaking anything, but the table gets
  noisy and it makes the subscription history harder to read.
- **Fix:** change the INSERT in the webhook handler to an upsert on
  `stripe_subscription_id`. If a row with that ID already exists and is
  `active`, update it in place (refresh `current_period_end`,
  `cancel_at_period_end`, etc.) rather than cancelling it and inserting
  a new one. Only insert a genuinely new row when the subscription ID has
  never been seen before (i.e. a new checkout).
- **Note:** the `subscription.deleted` path (downgrade to Free) can stay as-is
  — it marks the row cancelled and inserts a new free row, which is correct.

### `public.users` vs `auth.users` foreign-key inconsistency
- The original app tables FK to `public.users`; the new subscription/promise
  tables FK to `auth.users`. Both chains end up with the same delete
  behaviour today, but worth consolidating one day to avoid future
  surprises.

---

## Pre-launch checklist — bot / abuse defence

All five layers are now live. ✅

| Layer | Status |
|---|---|
| Cloudflare Turnstile on /register | ✅ Done |
| Disposable-email domain blocklist (~90 domains) | ✅ Done |
| Honeypot field on /register | ✅ Done |
| Velocity check on /take-promise (< 10 s rejected) | ✅ Done |
| IP-based signup rate limit (5/hour, 1-hour block) | ✅ Done |

### Operational monitoring — keep an eye on these post-launch
- Watch Resend send volume vs. confirmed signups — a sudden divergence
  means bots are getting through.
- Watch `promise_acceptances.created_at` velocity per IP/UA; the
  `user_agent` and `ip_address` columns let you analyse patterns
  retroactively even without a hard block.
- Consider adding Turnstile to `/take-promise` as a second gate if bot
  abuse on that form becomes an issue (it's a low-cost addition once
  the widget is already wired up on /register).

---

## Polish / nice-to-haves

### Empty-state on Reports when a user has zero data
- The "Last 3 months" chart and "All time" table behave OK on zero data,
  but a deliberate empty-state message would feel less broken.

### Dashboard cap warning before the cap is reached
- "You've used 2 of 2 PACTs — make the Promise for more" shown *next* to
  the New PACT button before they click it, not only after.

### Pre-fill display name on register error + suggest alternatives
- **Why:** when registration fails (e.g. display name taken, email issue), all
  fields currently clear and the user has to retype everything. This is especially
  frustrating for the display name since they now know it's taken and need to
  pick a variant.
- **Light fix:** add `DisplayName` as a bound property on `RegisterModel` so the
  field retains its value when the form re-renders after an error.
- **At scale:** if the app grows to thousands of users, the unique constraint
  means name collisions become common. Consider showing 2–3 available suggestions
  based on what the user typed (e.g. "PeterN", "Peter_82", "PeterM") — the same
  pattern GitHub uses. A simple query `select display_name from public.users where
  lower(display_name) like lower(@prefix) || '%' limit 20` can seed the suggestions.
- **Note:** the `users_display_name_ci_unique` index (migration 016) supports this
  lookup efficiently.
