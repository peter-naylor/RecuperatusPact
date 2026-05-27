using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using RecuperatusPact.Services;
using Stripe;
using Supabase;
using System.Text.Json.Serialization;
using EntitlementsService = RecuperatusPact.Services.EntitlementsService;

namespace RecuperatusPact.Pages
{
    public class SettingsModel : PageModel
    {
        private readonly Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;
        private readonly string _supabaseServiceKey;
        private readonly string _stripeSecretKey;
        private readonly EntitlementsService _entitlements;

        // ---- Profile -------------------------------------------------------
        public string DisplayName { get; set; } = "";
        public string CurrentTimezone { get; set; } = "UTC";

        // ---- Subscription --------------------------------------------------
        // Null means Free / no active paid subscription.
        public string? PlanDisplayName { get; set; }
        public bool IsPaidUser { get; set; }
        public bool CancelAtPeriodEnd { get; set; }
        public DateTime? CurrentPeriodEnd { get; set; }
        public string? StripeSubscriptionId { get; set; }

        // ---- Messages -------------------------------------------------------
        public string? SuccessMessage { get; set; }
        public string? ErrorMessage { get; set; }

        // Curated list of common IANA zones, grouped roughly by offset.
        // Covers the regions a habit-tracker beta is likely to draw from
        // without overwhelming users with the full 400+ zone list.
        public static readonly List<TimezoneOption> TimezoneOptions = new()
        {
            new("Pacific/Auckland",     "Auckland (NZ)"),
            new("Pacific/Fiji",         "Fiji"),
            new("Australia/Sydney",     "Sydney"),
            new("Australia/Brisbane",   "Brisbane"),
            new("Australia/Adelaide",   "Adelaide"),
            new("Australia/Perth",      "Perth"),
            new("Asia/Tokyo",           "Tokyo"),
            new("Asia/Seoul",           "Seoul"),
            new("Asia/Shanghai",        "Shanghai / Beijing"),
            new("Asia/Hong_Kong",       "Hong Kong"),
            new("Asia/Singapore",       "Singapore"),
            new("Asia/Bangkok",         "Bangkok"),
            new("Asia/Kolkata",         "Mumbai / Delhi"),
            new("Asia/Dubai",           "Dubai"),
            new("Europe/Moscow",        "Moscow"),
            new("Africa/Johannesburg",  "Johannesburg"),
            new("Europe/Berlin",        "Berlin"),
            new("Europe/Paris",         "Paris"),
            new("Europe/Madrid",        "Madrid"),
            new("Europe/Rome",          "Rome"),
            new("Europe/Stockholm",     "Stockholm"),
            new("Europe/Amsterdam",     "Amsterdam"),
            new("Europe/London",        "London"),
            new("Europe/Lisbon",        "Lisbon"),
            new("Atlantic/Reykjavik",   "Reykjavik"),
            new("UTC",                  "UTC"),
            new("America/Sao_Paulo",    "São Paulo"),
            new("America/Argentina/Buenos_Aires", "Buenos Aires"),
            new("America/Halifax",      "Halifax"),
            new("America/New_York",     "New York / Toronto"),
            new("America/Chicago",      "Chicago / Mexico City"),
            new("America/Denver",       "Denver"),
            new("America/Phoenix",      "Phoenix"),
            new("America/Los_Angeles",  "Los Angeles / Vancouver"),
            new("America/Anchorage",    "Anchorage"),
            new("Pacific/Honolulu",     "Honolulu"),
        };

        public record TimezoneOption(string Value, string Label);

        [BindProperty]
        public string Timezone { get; set; } = "UTC";

        public SettingsModel(
            Client supabase,
            IOptions<SupabaseSettings> settings,
            IOptions<StripeSettings> stripeSettings,
            EntitlementsService entitlements)
        {
            _supabase = supabase;
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
            _supabaseServiceKey = settings.Value.ServiceKey;
            _stripeSecretKey = stripeSettings.Value.SecretKey;
            _entitlements = entitlements;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var userId = HttpContext.Session.GetString("user_id");
            var accessToken = HttpContext.Session.GetString("access_token");
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(accessToken))
                return RedirectToPage("/Login");

            // display_name is currently read-only here — shown from session
            // but not editable. When we add display_name editing, remember
            // that migration 016 added a case-insensitive unique index
            // (users_display_name_ci_unique) so the PATCH must handle a
            // 409/unique-violation and surface it as a friendly error.
            DisplayName = HttpContext.Session.GetString("display_name") ?? "";
            CurrentTimezone = UserClock.FromSession(HttpContext);
            Timezone = CurrentTimezone;

            await LoadSubscriptionStateAsync(userId, accessToken);
            return Page();
        }

        // ---- Timezone save -------------------------------------------------

        public async Task<IActionResult> OnPostAsync()
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            DisplayName = HttpContext.Session.GetString("display_name") ?? "";
            CurrentTimezone = UserClock.FromSession(HttpContext);

            // Validate the submitted zone before persisting. Anything that
            // doesn't resolve drops to UTC rather than corrupting the user's
            // profile with a string the rest of the app can't use.
            string resolved;
            try
            {
                TimeZoneInfo.FindSystemTimeZoneById(Timezone);
                resolved = Timezone;
            }
            catch
            {
                ErrorMessage = "That timezone isn't recognised. Please pick from the list.";
                await LoadSubscriptionStateAsync(userId, accessToken);
                return Page();
            }

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var url = $"{_supabaseUrl}/rest/v1/users?id=eq.{userId}";
                var body = System.Text.Json.JsonSerializer.Serialize(
                    new { timezone = resolved });

                var req = new HttpRequestMessage(new HttpMethod("PATCH"), url)
                {
                    Content = new StringContent(
                        body, System.Text.Encoding.UTF8, "application/json")
                };
                var resp = await http.SendAsync(req);

                if (!resp.IsSuccessStatusCode)
                {
                    var err = await resp.Content.ReadAsStringAsync();
                    ErrorMessage = $"Could not save timezone: {err}";
                    await LoadSubscriptionStateAsync(userId, accessToken);
                    return Page();
                }

                // Update the live session so subsequent page loads in this
                // visit use the new timezone immediately.
                HttpContext.Session.SetString("timezone", resolved);
                CurrentTimezone = resolved;
                Timezone = resolved;
                SuccessMessage = "Timezone saved.";
                await LoadSubscriptionStateAsync(userId, accessToken);
                return Page();
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                await LoadSubscriptionStateAsync(userId, accessToken);
                return Page();
            }
        }

        // ---- Subscription cancellation ------------------------------------

        public async Task<IActionResult> OnPostCancelAsync()
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            DisplayName = HttpContext.Session.GetString("display_name") ?? "";
            CurrentTimezone = UserClock.FromSession(HttpContext);
            Timezone = CurrentTimezone;

            await LoadSubscriptionStateAsync(userId, accessToken);

            if (!IsPaidUser || string.IsNullOrEmpty(StripeSubscriptionId))
            {
                ErrorMessage = "No active paid subscription found.";
                return Page();
            }

            if (CancelAtPeriodEnd)
            {
                // Already scheduled — nothing to do
                ErrorMessage = "Your subscription is already scheduled to cancel.";
                return Page();
            }

            try
            {
                // Tell Stripe to cancel at the end of the billing period.
                // The subscription stays active; when the period ends Stripe fires
                // customer.subscription.deleted which our webhook handler already
                // catches and downgrades the user to Free.
                StripeConfiguration.ApiKey = _stripeSecretKey;
                var service = new SubscriptionService();
                var updated = await service.UpdateAsync(
                    StripeSubscriptionId,
                    new SubscriptionUpdateOptions
                    {
                        CancelAtPeriodEnd = true,
                    });

                // Mirror the flag + period end in our DB (service key bypasses RLS).
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseServiceKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabaseServiceKey}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var periodEnd = updated.CurrentPeriodEnd.ToUniversalTime();

                var patchUrl = $"{_supabaseUrl}/rest/v1/user_subscriptions" +
                               $"?user_id=eq.{userId}&status=eq.active";
                var patchBody = System.Text.Json.JsonSerializer.Serialize(new
                {
                    cancel_at_period_end = true,
                    current_period_end   = periodEnd,
                });
                var patchReq = new HttpRequestMessage(new HttpMethod("PATCH"), patchUrl)
                {
                    Content = new StringContent(
                        patchBody, System.Text.Encoding.UTF8, "application/json")
                };
                await http.SendAsync(patchReq);

                // Reload so the page reflects the new state.
                await LoadSubscriptionStateAsync(userId, accessToken);
                SuccessMessage =
                    $"Your subscription will not renew. You'll keep full access until " +
                    $"{(CurrentPeriodEnd.HasValue ? CurrentPeriodEnd.Value.ToString("d MMMM yyyy") : "the end of your billing period")}.";
            }
            catch (StripeException ex)
            {
                ErrorMessage = $"Could not cancel subscription: {ex.StripeError?.Message ?? ex.Message}";
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Something went wrong: {ex.Message}";
            }

            return Page();
        }

        // ---- Helper --------------------------------------------------------

        private async Task LoadSubscriptionStateAsync(string userId, string accessToken)
        {
            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            IsPaidUser = ent.PlanId != "free";
            PlanDisplayName = IsPaidUser ? ent.PlanDisplayName : null;
            CancelAtPeriodEnd = ent.CancelAtPeriodEnd;
            CurrentPeriodEnd = ent.CurrentPeriodEnd;
            StripeSubscriptionId = ent.StripeSubscriptionId;
        }
    }
}
