using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    /// <summary>
    /// Public, unauthenticated view of a single PACT at /p/{id}.
    ///
    /// Uses the service role key so we can:
    ///   1. Check whether the PACT exists at all.
    ///   2. Read the owner's display_name and timezone from public.users.
    ///
    /// Visibility is enforced in application code: if the pact row doesn't
    /// have visibility = 'public' (e.g. changed back to private, or the
    /// PACT was deleted) we show a generic "no longer available" message
    /// without revealing which case it is.
    /// </summary>
    public class PublicPactModel : PageModel
    {
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;    // anon key  — for apikey header
        private readonly string _serviceKey;     // service key — for Bearer token

        // ---- Page state ---------------------------------------------------

        public bool   IsAvailable    { get; set; }

        // PACT details (populated when IsAvailable = true)
        public string? PactTitle     { get; set; }
        public string? AttributeLetter   { get; set; }
        public string? AttributeFullName { get; set; }
        public string? FrequencyLabel    { get; set; }
        public int     FrequencyValue    { get; set; }
        public string? StartDate         { get; set; }
        public string? StatusId          { get; set; }
        public bool    IsCompleted       => StatusId == "completed";

        // Owner display
        public string OwnerDisplayName { get; set; } = "";

        // Stats
        public int CompletedDays  { get; set; }
        public int TotalDays      { get; set; }
        public int BestStreak     { get; set; }
        public int CurrentStreak  { get; set; }
        public int CompletionRate { get; set; }   // 0–100

        // Used to build the canonical share URL in the view so it's consistent
        // with the actual request host (works correctly in both dev and prod).
        public string ShareUrl { get; set; } = "";

        public PublicPactModel(IOptions<SupabaseSettings> settings)
        {
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
            _serviceKey  = settings.Value.ServiceKey;
        }

        public async Task<IActionResult> OnGetAsync(string id)
        {
            // Build canonical URL from actual request host so it's correct in
            // both dev (localhost:xxxx) and production (app.recuperatus.com).
            ShareUrl = $"{Request.Scheme}://{Request.Host}/p/{id}";

            var pact = await LoadPactAsync(id);

            // If the PACT doesn't exist or isn't public, show the graceful message.
            // We deliberately don't distinguish the two cases.
            if (pact == null || pact.Visibility != "public")
            {
                IsAvailable = false;
                return Page();
            }

            IsAvailable      = true;
            PactTitle        = pact.Title;
            FrequencyValue   = pact.FrequencyValue;
            FrequencyLabel   = pact.FrequencyType?.Label;
            StartDate        = pact.StartDate;
            StatusId         = pact.StatusId;
            AttributeLetter  = pact.Attribute?.Letter;
            AttributeFullName = pact.Attribute?.FullName;

            // Load owner display_name + timezone so stats are computed in
            // their local date context and the page shows their name.
            var owner = await LoadOwnerAsync(pact.UserId);
            OwnerDisplayName = owner?.DisplayName ?? "Someone";
            var timezone     = owner?.Timezone ?? "UTC";

            ComputeStats(pact, timezone);

            return Page();
        }

        // ---- Private helpers ----------------------------------------------

        private async Task<PublicPactRow?> LoadPactAsync(string pactId)
        {
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey",        _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_serviceKey}");

                // Select visibility so we can check it before rendering.
                // Joins pull in attribute, frequency label, and completion
                // entries for stats. No user_id filter — we're the service
                // role and want to find the row whether or not it's public.
                var url = $"{_supabaseUrl}/rest/v1/pacts" +
                          $"?select=id,user_id,title,visibility,status_id," +
                          $"frequency_value,frequency_type_id,start_date,completed_at," +
                          $"recuperatus_attributes(letter,full_name)," +
                          $"frequency_types(label)," +
                          $"pact_entries(entry_date,completed)" +
                          $"&id=eq.{pactId}" +
                          $"&limit=1";

                var json = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<PublicPactRow>>(json);

                return rows?.FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private async Task<PublicOwnerRow?> LoadOwnerAsync(string? userId)
        {
            if (string.IsNullOrEmpty(userId)) return null;
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey",        _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_serviceKey}");

                var url = $"{_supabaseUrl}/rest/v1/users" +
                          $"?select=display_name,timezone" +
                          $"&id=eq.{userId}" +
                          $"&limit=1";

                var json = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<PublicOwnerRow>>(json);

                return rows?.FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private void ComputeStats(PublicPactRow pact, string timezone)
        {
            var entries = pact.Entries ?? new();
            CompletedDays = entries.Count(e => e.Completed);

            // TotalDays: span from start to completion date (or entry count
            // for open-ended / still-active PACTs).
            if (DateTime.TryParse(pact.StartDate, out var startD)
                && pact.CompletedAt.HasValue)
            {
                var endLocal = Services.UserClock.LocalDateOf(pact.CompletedAt.Value, timezone);
                TotalDays = Math.Max(1, (int)(endLocal - startD).TotalDays + 1);
            }
            else
            {
                TotalDays = Math.Max(1, entries.Count > 0 ? entries.Count : 1);
            }

            CompletionRate = (int)Math.Round(CompletedDays * 100.0 / TotalDays);

            // Sort completed entries ascending by date for streak calculations.
            var sorted = entries
                .Where(e => e.Completed)
                .Select(e => DateTime.TryParse(e.EntryDate, out var d) ? d : (DateTime?)null)
                .Where(d => d.HasValue)
                .Select(d => d!.Value.Date)
                .OrderBy(d => d)
                .ToList();

            if (sorted.Count == 0)
            {
                BestStreak    = 0;
                CurrentStreak = 0;
                return;
            }

            // Best streak — longest run of consecutive calendar days.
            var best = 1; var run = 1;
            for (int i = 1; i < sorted.Count; i++)
            {
                if ((sorted[i] - sorted[i - 1]).Days == 1) { run++; if (run > best) best = run; }
                else run = 1;
            }
            BestStreak = best;

            // Current streak — consecutive days ending on or immediately
            // before today (in the owner's timezone). A one-day gap since
            // yesterday is allowed so a user doesn't lose their streak
            // between midnight and when they next check in.
            var today = Services.UserClock.TodayIn(timezone);
            var cur = 0;
            for (int i = sorted.Count - 1; i >= 0; i--)
            {
                var diff = (today - sorted[i]).Days;
                if (diff <= cur + 1) { cur++; }
                else break;
            }
            CurrentStreak = cur;
        }

        // ---- DTOs for JSON deserialisation --------------------------------

        private class PublicPactRow
        {
            [JsonPropertyName("id")]
            public string? Id { get; set; }

            [JsonPropertyName("user_id")]
            public string? UserId { get; set; }

            [JsonPropertyName("title")]
            public string? Title { get; set; }

            [JsonPropertyName("visibility")]
            public string? Visibility { get; set; }

            [JsonPropertyName("status_id")]
            public string? StatusId { get; set; }

            [JsonPropertyName("frequency_value")]
            public int FrequencyValue { get; set; }

            [JsonPropertyName("start_date")]
            public string? StartDate { get; set; }

            [JsonPropertyName("completed_at")]
            public DateTime? CompletedAt { get; set; }

            [JsonPropertyName("recuperatus_attributes")]
            public RecuperatusAttribute? Attribute { get; set; }

            [JsonPropertyName("frequency_types")]
            public FrequencyType? FrequencyType { get; set; }

            [JsonPropertyName("pact_entries")]
            public List<PublicEntryRow>? Entries { get; set; }
        }

        private class PublicEntryRow
        {
            [JsonPropertyName("entry_date")]
            public string? EntryDate { get; set; }

            [JsonPropertyName("completed")]
            public bool Completed { get; set; }
        }

        private class PublicOwnerRow
        {
            [JsonPropertyName("display_name")]
            public string? DisplayName { get; set; }

            [JsonPropertyName("timezone")]
            public string? Timezone { get; set; }
        }
    }
}
