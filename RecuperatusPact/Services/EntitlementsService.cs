using Microsoft.Extensions.Options;
using Supabase;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Services
{
    /// <summary>
    /// What a given user is allowed to do, derived from their active subscription.
    /// All gating code reads off this object so plan limits never get hardcoded.
    /// </summary>
    public class UserEntitlements
    {
        public string PlanId { get; set; } = "free";
        public string PlanDisplayName { get; set; } = "Free";

        // null on any Max* property means unlimited.
        public int? MaxActivePacts { get; set; } = 2;
        public int? MaxPartnersPerPact { get; set; } = 1;

        public bool AllowRetrospectives { get; set; } = false;
        public bool AllowReminders { get; set; } = false;
        public bool FullReports { get; set; } = false;

        public DateTime? ExpiresAt { get; set; }
        public string Status { get; set; } = "active";

        // Stripe subscription ID — needed by Settings page to call Stripe API.
        public string? StripeSubscriptionId { get; set; }

        // Cancellation state — populated for paid/Promise subscriptions only.
        // When CancelAtPeriodEnd is true the user has requested cancellation;
        // access continues until CurrentPeriodEnd, then the Stripe webhook
        // fires customer.subscription.deleted which downgrades them to Free.
        public bool CancelAtPeriodEnd { get; set; } = false;
        public DateTime? CurrentPeriodEnd { get; set; }

        public bool IsAtPactLimit(int currentActiveCount)
            => MaxActivePacts.HasValue && currentActiveCount >= MaxActivePacts.Value;

        public bool IsAtPartnerLimit(int currentPartnerCount)
            => MaxPartnersPerPact.HasValue && currentPartnerCount >= MaxPartnersPerPact.Value;

        /// <summary>Convenience for views: "you have 17 days left on your Promise".</summary>
        public int? DaysUntilExpiry
        {
            get
            {
                if (!ExpiresAt.HasValue) return null;
                var days = (int)Math.Ceiling((ExpiresAt.Value - DateTime.UtcNow).TotalDays);
                return days < 0 ? 0 : days;
            }
        }
    }

    /// <summary>
    /// Loads the current user's active subscription + plan row from Supabase
    /// and projects it down to a <see cref="UserEntitlements"/>. Fails closed:
    /// any error (or an active row that's past its expires_at) returns the
    /// Free defaults so we never accidentally over-grant.
    /// </summary>
    public class EntitlementsService
    {
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;

        public EntitlementsService(IOptions<SupabaseSettings> settings)
        {
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
        }

        public async Task<UserEntitlements> GetForUserAsync(
            string? userId, string? accessToken)
        {
            // Default = Free. Any failure to read leaves us here, so an outage
            // of the subscriptions table never accidentally hands someone
            // unlimited PACTs.
            var fallback = new UserEntitlements();

            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(accessToken))
                return fallback;

            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");

                var url = $"{_supabaseUrl}/rest/v1/user_subscriptions" +
                    $"?select=plan_id,status,expires_at," +
                    $"stripe_subscription_id,cancel_at_period_end,current_period_end," +
                    $"plans(id,display_name,max_active_pacts,max_partners_per_pact," +
                    $"allow_retrospectives,allow_reminders,full_reports)" +
                    $"&user_id=eq.{userId}" +
                    $"&status=eq.active" +
                    $"&limit=1";

                var response = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<SubscriptionRow>>(response);
                var row = rows?.FirstOrDefault();

                if (row?.Plan == null) return fallback;

                // Defence-in-depth: if a Promise subscription is past expiry but
                // the daily expiry job hasn't flipped it to 'expired' yet, treat
                // it as Free until it gets cleaned up. Never serve over-privileged
                // content past day 90.
                if (row.ExpiresAt.HasValue && row.ExpiresAt.Value < DateTime.UtcNow)
                    return fallback;

                return new UserEntitlements
                {
                    PlanId = row.PlanId ?? "free",
                    PlanDisplayName = row.Plan.DisplayName ?? "Free",
                    MaxActivePacts = row.Plan.MaxActivePacts,
                    MaxPartnersPerPact = row.Plan.MaxPartnersPerPact,
                    AllowRetrospectives = row.Plan.AllowRetrospectives,
                    AllowReminders = row.Plan.AllowReminders,
                    FullReports = row.Plan.FullReports,
                    ExpiresAt = row.ExpiresAt,
                    Status = row.Status ?? "active",
                    CancelAtPeriodEnd = row.CancelAtPeriodEnd,
                    CurrentPeriodEnd = row.CurrentPeriodEnd,
                    StripeSubscriptionId = row.StripeSubscriptionId,
                };
            }
            catch
            {
                return fallback;
            }
        }

        // ---- internal DTOs ------------------------------------------------

        private class SubscriptionRow
        {
            [JsonPropertyName("plan_id")]
            public string? PlanId { get; set; }

            [JsonPropertyName("status")]
            public string? Status { get; set; }

            [JsonPropertyName("expires_at")]
            public DateTime? ExpiresAt { get; set; }

            [JsonPropertyName("stripe_subscription_id")]
            public string? StripeSubscriptionId { get; set; }

            [JsonPropertyName("cancel_at_period_end")]
            public bool CancelAtPeriodEnd { get; set; }

            [JsonPropertyName("current_period_end")]
            public DateTime? CurrentPeriodEnd { get; set; }

            [JsonPropertyName("plans")]
            public PlanRow? Plan { get; set; }
        }

        private class PlanRow
        {
            [JsonPropertyName("id")]
            public string? Id { get; set; }

            [JsonPropertyName("display_name")]
            public string? DisplayName { get; set; }

            [JsonPropertyName("max_active_pacts")]
            public int? MaxActivePacts { get; set; }

            [JsonPropertyName("max_partners_per_pact")]
            public int? MaxPartnersPerPact { get; set; }

            [JsonPropertyName("allow_retrospectives")]
            public bool AllowRetrospectives { get; set; }

            [JsonPropertyName("allow_reminders")]
            public bool AllowReminders { get; set; }

            [JsonPropertyName("full_reports")]
            public bool FullReports { get; set; }
        }
    }
}
