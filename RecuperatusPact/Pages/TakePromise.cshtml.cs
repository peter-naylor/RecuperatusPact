using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using RecuperatusPact.Services;
using Supabase;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    /// <summary>
    /// The "make the PACT Promise" upgrade flow. A signed-in user reviews the
    /// five commitments, ticks the consent box, and gets their subscription
    /// upgraded from Free → Promise (90-day expiry). We also persist a row in
    /// promise_acceptances for the legal record.
    /// </summary>
    public class TakePromiseModel : PageModel
    {
        private readonly Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;
        private readonly EntitlementsService _entitlements;

        // Bump this when the wording of the commitments changes so historical
        // records stay accurate to whatever the user actually agreed to.
        private const int CurrentPromiseVersion = 1;

        public string? ErrorMessage { get; set; }
        public string? SlowDownMessage { get; set; }
        public string? CurrentPlanId { get; set; }
        public bool AlreadyOnPromise { get; set; }
        public bool AlreadyOnPaid { get; set; }

        // UTC timestamp injected into the form on GET and checked on POST to
        // detect submissions that arrived too quickly to represent a human
        // reading five commitments.
        public string PageLoadedAt { get; set; } = "";

        [BindProperty]
        public bool AcceptedAll { get; set; }

        public TakePromiseModel(
            Client supabase,
            IOptions<SupabaseSettings> settings,
            EntitlementsService entitlements)
        {
            _supabase = supabase;
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
            _entitlements = entitlements;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            PageLoadedAt = DateTime.UtcNow.ToString("O");
            await PopulateCurrentPlan(userId, accessToken);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            await PopulateCurrentPlan(userId, accessToken);

            // Velocity check: if the form was submitted less than 10 seconds
            // after the page loaded, it's almost certainly a bot. Show a gentle
            // nudge rather than a hard error — a human who was just quick can
            // simply re-submit after taking a moment.
            // We reset PageLoadedAt to now so the fresh render gives them a
            // clean 10-second window for their retry.
            var loadedAtRaw = Request.Form["page_loaded_at"].ToString();
            if (DateTime.TryParse(loadedAtRaw, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out var loadedAt)
                && (DateTime.UtcNow - loadedAt).TotalSeconds < 10)
            {
                PageLoadedAt = DateTime.UtcNow.ToString("O");
                SlowDownMessage =
                    "Take a moment with each commitment — they're the foundation " +
                    "of your next 90 days. When you're ready, tick the box and try again.";
                return Page();
            }

            // Always stamp a fresh load time before any Page() return so the
            // velocity window resets correctly on re-renders.
            PageLoadedAt = DateTime.UtcNow.ToString("O");

            // Friendly guards: re-running the flow shouldn't do anything weird.
            if (AlreadyOnPaid)
            {
                ErrorMessage = "You're already on the Paid plan — no need to make the Promise.";
                return Page();
            }
            if (AlreadyOnPromise)
            {
                ErrorMessage = "You've already made the PACT Promise. Welcome back.";
                return RedirectToPage("/Dashboard");
            }
            if (!AcceptedAll)
            {
                ErrorMessage = "Please tick the box to confirm all five commitments.";
                return Page();
            }

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                // Step 1: flip the current active 'free' subscription to expired.
                // We don't have to find its id explicitly — the partial unique
                // index ensures there's at most one active row per user.
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");

                var expireUrl = $"{_supabaseUrl}/rest/v1/user_subscriptions" +
                    $"?user_id=eq.{userId}" +
                    $"&status=eq.active";

                var expireBody = System.Text.Json.JsonSerializer.Serialize(new
                {
                    status = "expired",
                    updated_at = DateTime.UtcNow
                });

                var expireReq = new HttpRequestMessage(new HttpMethod("PATCH"), expireUrl)
                {
                    Content = new StringContent(
                        expireBody, System.Text.Encoding.UTF8, "application/json")
                };
                var expireResp = await http.SendAsync(expireReq);

                if (!expireResp.IsSuccessStatusCode)
                {
                    var err = await expireResp.Content.ReadAsStringAsync();
                    ErrorMessage = $"Could not update your subscription: {err}";
                    return Page();
                }

                // Step 2: insert a fresh 'active' Promise subscription with a
                // 90-day expiry. The day-75 reminder job (TODO) will scan
                // expires_at for upcoming endings.
                var startedAt = DateTime.UtcNow;
                var expiresAt = startedAt.AddDays(90);

                var insertUrl = $"{_supabaseUrl}/rest/v1/user_subscriptions";
                var insertBody = System.Text.Json.JsonSerializer.Serialize(new
                {
                    user_id = userId,
                    plan_id = "promise",
                    status = "active",
                    started_at = startedAt,
                    expires_at = expiresAt,
                    source = "promise"
                });

                var insertHttp = new HttpClient();
                insertHttp.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                insertHttp.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                insertHttp.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var insertResp = await insertHttp.PostAsync(insertUrl,
                    new StringContent(insertBody, System.Text.Encoding.UTF8, "application/json"));

                if (!insertResp.IsSuccessStatusCode)
                {
                    var err = await insertResp.Content.ReadAsStringAsync();
                    ErrorMessage = $"Could not start your Promise: {err}";
                    return Page();
                }

                // Step 3: record the acceptance for the audit trail.
                var acceptUrl = $"{_supabaseUrl}/rest/v1/promise_acceptances";
                var acceptBody = System.Text.Json.JsonSerializer.Serialize(new
                {
                    user_id = userId,
                    promise_version = CurrentPromiseVersion,
                    user_agent = Request.Headers["User-Agent"].ToString(),
                });

                var acceptHttp = new HttpClient();
                acceptHttp.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                acceptHttp.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                acceptHttp.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                await acceptHttp.PostAsync(acceptUrl,
                    new StringContent(acceptBody, System.Text.Encoding.UTF8, "application/json"));
                // Failure of the audit insert is non-fatal for the user flow —
                // they've already been upgraded; we log via the exception path.

                return RedirectToPage("/Dashboard");
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                return Page();
            }
        }

        private async Task PopulateCurrentPlan(string userId, string accessToken)
        {
            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            CurrentPlanId = ent.PlanId;
            AlreadyOnPromise = ent.PlanId == "promise";
            AlreadyOnPaid = ent.PlanId == "paid";
        }
    }
}
