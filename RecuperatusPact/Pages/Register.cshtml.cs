using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class RegisterModel : PageModel
    {
        private readonly Supabase.Client                   _supabase;
        private readonly string                            _supabaseUrl;
        private readonly string                            _supabaseKey;
        private readonly TurnstileService                  _turnstile;
        private readonly Services.RegistrationRateLimiter  _rateLimiter;
        private readonly Services.DisposableEmailBlocklist _emailBlocklist;

        public string? ErrorMessage { get; set; }

        // Plan intent ('free' | 'promise' | 'paid') captured from the ?plan=
        // query param and rendered into the form as a hidden field. Persisted
        // into auth metadata at sign-up so we can route the user to the right
        // place after they confirm email and log in.
        public string SelectedPlan { get; set; } = "free";

        // Banner shown above the form so the user knows what they signed up for.
        public string? PlanNotice { get; set; }

        // Referral channel from the ?source= query parameter (e.g. linkedin,
        // reddit, email, direct). Rendered into a hidden field so it survives
        // the POST even if the user takes time to fill in the form.
        public string SignupSource { get; set; } = "";

        public RegisterModel(
            Supabase.Client supabase,
            IOptions<SupabaseSettings> settings,
            TurnstileService turnstile,
            Services.RegistrationRateLimiter rateLimiter,
            Services.DisposableEmailBlocklist emailBlocklist)
        {
            _supabase       = supabase;
            _supabaseUrl    = settings.Value.Url;
            _supabaseKey    = settings.Value.AnonKey;
            _turnstile      = turnstile;
            _rateLimiter    = rateLimiter;
            _emailBlocklist = emailBlocklist;
        }

        public async Task<IActionResult> OnGetAsync(string? plan, string? source)
        {
            if (await IsBetaFull())
                return RedirectToPage("/Waitlist");

            ApplyPlanIntent(plan);
            SignupSource = SanitiseSource(source);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(
            string email, string password, string displayName,
            string? plan, string? timezone, string? website, string? source,
            [FromForm(Name = "cf-turnstile-response")] string? turnstileToken)
        {
            // IP rate limit: max 5 registration attempts per IP per hour.
            // Uses X-Forwarded-For first (set by Cloudflare) so we see the
            // real client IP rather than Cloudflare's edge node address.
            var clientIp = Request.Headers["CF-Connecting-IP"].FirstOrDefault()
                        ?? Request.Headers["X-Forwarded-For"].FirstOrDefault()
                        ?? HttpContext.Connection.RemoteIpAddress?.ToString()
                        ?? "";

            if (!_rateLimiter.TryRecord(clientIp))
            {
                ApplyPlanIntent(plan);
                ErrorMessage = _rateLimiter.BlockMessage(clientIp);
                return Page();
            }

            // Honeypot check: the 'website' field is hidden off-screen and
            // no real user will fill it. If it arrives with a value, the
            // submission is almost certainly from a bot. Silently fake success
            // so the operator doesn't know they were caught.
            if (!string.IsNullOrEmpty(website))
                return RedirectToPage("/Login",
                    new { message = "Account created! Please confirm your email then sign in." });

            // Cloudflare Turnstile verification. The widget injects the token
            // automatically; a missing or invalid token means the form was
            // submitted without passing the challenge.
            var remoteIp = HttpContext.Connection.RemoteIpAddress?.ToString()
                        ?? Request.Headers["X-Forwarded-For"].FirstOrDefault();

            if (!await _turnstile.VerifyAsync(turnstileToken, remoteIp))
            {
                ApplyPlanIntent(plan);
                ErrorMessage = "Security check failed. Please refresh the page and try again.";
                return Page();
            }

            // Disposable email check: reject known throwaway domains.
            if (_emailBlocklist.IsBlocked(email))
            {
                ApplyPlanIntent(plan);
                ErrorMessage = "Please use a permanent email address to create an account.";
                return Page();
            }

            // Check beta limit again on POST to prevent bypassing via direct POST
            if (await IsBetaFull())
                return RedirectToPage("/Waitlist");

            ApplyPlanIntent(plan);
            var resolvedSource = SanitiseSource(source);
            SignupSource = resolvedSource;

            // Sanitise the timezone — accept anything .NET 8 / ICU can parse,
            // fall back to UTC so a missing or junk value never blocks signup.
            var resolvedTimezone = ResolveTimezoneOrUtc(timezone);

            try
            {
                // Everyone signs up to Free. The DB trigger inserts the
                // 'free' user_subscriptions row automatically. The Promise
                // upgrade is a deliberate post-login action; Paid waits on
                // Stripe.
                var metadata = new Dictionary<string, object>
                {
                    { "display_name", displayName },
                    { "timezone", resolvedTimezone },
                };

                // Stash the user's intent so the Login flow can route them
                // (e.g. Promise users → /take-promise on first login).
                if (SelectedPlan != "free")
                    metadata["intended_plan"] = SelectedPlan;

                // Record referral channel for internal analytics.
                if (!string.IsNullOrEmpty(resolvedSource))
                    metadata["signup_source"] = resolvedSource;

                var session = await _supabase.Auth.SignUp(email, password,
                    new Supabase.Gotrue.SignUpOptions
                    {
                        Data = metadata
                    });

                if (session?.User != null)
                {
                    // Persist timezone (and signup_source if present) onto
                    // public.users so the Login path can read them. Non-fatal
                    // if this PATCH errors — /settings can fix timezone later.
                    await TryPersistUserFields(
                        session.User.Id!, session.AccessToken,
                        resolvedTimezone, resolvedSource);


                    var message = SelectedPlan switch
                    {
                        "promise" =>
                            "Account created! Please confirm your email, " +
                            "then sign in to make the PACT Promise.",
                        "paid" =>
                            "Account created! Please confirm your email, then sign in " +
                            "and we'll take you straight to checkout for the Paid plan.",
                        _ =>
                            "Account created! Please confirm your email then sign in.",
                    };

                    return RedirectToPage("/Login", new { message });
                }

                ErrorMessage = "Something went wrong. Please try again.";
                return Page();
            }
            catch (Exception ex)
            {
                // Translate the Postgres unique-constraint violation into a
                // human-readable message. The error text from Supabase /
                // PostgREST contains "users_display_name_ci_unique" when the
                // trigger on auth.users fires and hits the duplicate display
                // name index added in migration 016.
                ErrorMessage = IsDisplayNameConflict(ex)
                    ? "That display name is already taken — please choose another."
                    : ex.Message;
                return Page();
            }
        }

        private static bool IsDisplayNameConflict(Exception ex)
        {
            var msg = ex.Message ?? "";
            // PostgREST surfaces the constraint name in its error body.
            // Match both the index name and a generic "display_name" mention
            // so minor Supabase version differences don't slip through as raw
            // Postgres errors.
            return msg.Contains("users_display_name_ci_unique",
                       StringComparison.OrdinalIgnoreCase)
                || (msg.Contains("unique", StringComparison.OrdinalIgnoreCase)
                    && msg.Contains("display_name", StringComparison.OrdinalIgnoreCase));
        }

        private static string ResolveTimezoneOrUtc(string? timezone)
        {
            if (string.IsNullOrWhiteSpace(timezone)) return "UTC";
            try
            {
                // .NET 8 accepts IANA names natively. If it doesn't resolve,
                // we'd rather store UTC than a string the rest of the app
                // can't use.
                TimeZoneInfo.FindSystemTimeZoneById(timezone);
                return timezone;
            }
            catch
            {
                return "UTC";
            }
        }

        private async Task TryPersistUserFields(
            string userId, string? accessToken, string timezone, string? signupSource)
        {
            if (string.IsNullOrEmpty(accessToken)) return;
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {accessToken}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var url = $"{_supabaseUrl}/rest/v1/users?id=eq.{userId}";

                // Build the PATCH payload — always include timezone; include
                // signup_source only when one was captured so we don't overwrite
                // a NULL with another NULL unnecessarily.
                object patchBody = string.IsNullOrEmpty(signupSource)
                    ? (object)new { timezone }
                    : new { timezone, signup_source = signupSource };

                var body = System.Text.Json.JsonSerializer.Serialize(patchBody);
                var req = new HttpRequestMessage(new HttpMethod("PATCH"), url)
                {
                    Content = new StringContent(
                        body, System.Text.Encoding.UTF8, "application/json")
                };
                await http.SendAsync(req);
            }
            catch
            {
                // Non-fatal — login + /settings can still recover.
            }
        }

        /// <summary>
        /// Accepts known referral channel values and returns them unchanged;
        /// returns an empty string for anything unrecognised. Keeps the data
        /// clean without blocking anyone from signing up.
        /// </summary>
        private static string SanitiseSource(string? source)
        {
            return (source ?? "").Trim().ToLowerInvariant() switch
            {
                "linkedin" => "linkedin",
                "reddit"   => "reddit",
                "email"    => "email",
                "direct"   => "direct",
                "twitter"  => "twitter",
                "facebook" => "facebook",
                "nesslabs" => "nesslabs",
                _          => "",
            };
        }

        private void ApplyPlanIntent(string? plan)
        {
            var normalized = (plan ?? "").Trim().ToLowerInvariant();
            SelectedPlan = normalized switch
            {
                "promise" => "promise",
                "paid"    => "paid",
                _         => "free",
            };

            PlanNotice = SelectedPlan switch
            {
                "promise" =>
                    "You're signing up to take the PACT Promise. We'll walk you " +
                    "through the five commitments after you confirm your email.",
                "paid" =>
                    "Create your account and we'll take you straight to checkout for the Paid plan.",
                _ => null,
            };
        }

        private async Task<bool> IsBetaFull()
        {
            // Counts users by deserialising the returned JSON array rather
            // than reading the Content-Range header — the header lives on
            // response.Content.Headers in .NET (not response.Headers), so
            // the old TryGetValues call silently missed it and the beta
            // cap never enforced. Counting rows is foolproof at this scale
            // (we're checking a 100-user limit).
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabaseKey}");

                var json = await http.GetStringAsync(
                    $"{_supabaseUrl}/rest/v1/users?select=id");

                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<BetaIdRow>>(json);

                return (rows?.Count ?? 0) >= 100;
            }
            catch
            {
                // If the count call fails outright, don't block registration —
                // a flaky network shouldn't stop people signing up.
                return false;
            }
        }

        private class BetaIdRow
        {
            [JsonPropertyName("id")]
            public string? Id { get; set; }
        }
    }
}