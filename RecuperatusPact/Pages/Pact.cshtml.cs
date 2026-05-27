using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using RecuperatusPact.Services;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class RetrospectiveData
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("grade")]
        public string? Grade { get; set; }

        [JsonPropertyName("went_well")]
        public string? WentWell { get; set; }

        [JsonPropertyName("went_poorly")]
        public string? WentPoorly { get; set; }

        [JsonPropertyName("next_actions")]
        public string? NextActions { get; set; }

        [JsonPropertyName("context")]
        public string? Context { get; set; }
    }

    public class ReminderData
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("frequency_id")]
        public string? FrequencyId { get; set; }

        [JsonPropertyName("reminder_time")]
        public string? ReminderTime { get; set; }   // "HH:MM:SS" from Postgres

        [JsonPropertyName("is_active")]
        public bool IsActive { get; set; }
    }

    public class PactModel : PageModel
    {
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;
        private readonly EntitlementsService _entitlements;

        // ---- Page state ---------------------------------------------------

        public PactData?          Pact              { get; set; }
        public RetrospectiveData? Retrospective     { get; set; }
        public ReminderData?      Reminder          { get; set; }
        public bool               AllowRetro        { get; set; }
        public bool               AllowReminders    { get; set; }
        public string?            ErrorMessage      { get; set; }
        public string?            SuccessMessage    { get; set; }
        public string             UserTimezone      { get; set; } = "UTC";

        // Frequency options (hardcoded — matches reminder_frequencies table seed data).
        public static readonly IReadOnlyList<(string Id, string Label, bool HidesTimePicker)> FrequencyOptions =
            new[]
            {
                ("daily",              "Daily — at my chosen time",        false),
                ("on_scheduled_days",  "On days I haven't hit my target",  false),
                ("one_hour_before",    "One hour before midnight (11 pm)", true),
            };

        // Computed stats shown on the page
        public int  CompletedDays  { get; set; }
        public int  TotalDays      { get; set; }
        public int  BestStreak     { get; set; }
        public int  CompletionRate { get; set; }  // 0–100

        public PactModel(
            IOptions<SupabaseSettings> settings,
            EntitlementsService entitlements)
        {
            _supabaseUrl  = settings.Value.Url;
            _supabaseKey  = settings.Value.AnonKey;
            _entitlements = entitlements;
        }

        public async Task<IActionResult> OnGetAsync(string id)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId      = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            UserTimezone = UserClock.FromSession(HttpContext);

            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            AllowRetro      = ent.AllowRetrospectives;
            AllowReminders  = ent.AllowReminders;

            await LoadPactAsync(id, userId, accessToken);

            if (Pact == null)
                return RedirectToPage("/Dashboard");

            await LoadRetrospectiveAsync(id, userId, accessToken);
            await LoadReminderAsync(id, userId, accessToken);
            ComputeStats();

            return Page();
        }

        public async Task<IActionResult> OnPostSaveRetroAsync(
            string id,
            string grade,
            string? wentWell,
            string? wentPoorly,
            string? nextActions)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId      = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            UserTimezone = UserClock.FromSession(HttpContext);

            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            AllowRetro      = ent.AllowRetrospectives;
            AllowReminders  = ent.AllowReminders;

            if (!AllowRetro)
            {
                ErrorMessage = "Retrospectives are not available on your current plan.";
                await LoadPactAsync(id, userId, accessToken);
                await LoadRetrospectiveAsync(id, userId, accessToken);
                await LoadReminderAsync(id, userId, accessToken);
                ComputeStats();
                return Page();
            }

            if (grade != "+" && grade != "-")
            {
                ErrorMessage = "Please select a grade (+ or -) before saving.";
                await LoadPactAsync(id, userId, accessToken);
                await LoadRetrospectiveAsync(id, userId, accessToken);
                await LoadReminderAsync(id, userId, accessToken);
                ComputeStats();
                return Page();
            }

            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey",        _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");
                http.DefaultRequestHeaders.Add("Prefer",
                    "resolution=merge-duplicates,return=minimal");

                // Upsert on (pact_id, user_id, context) so editing replaces
                // the existing row rather than inserting a duplicate.
                var url = $"{_supabaseUrl}/rest/v1/retrospectives" +
                          $"?on_conflict=pact_id,user_id,context";

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    pact_id      = id,
                    user_id      = userId,
                    context      = "end_of_pact",
                    grade        = grade,
                    went_well    = string.IsNullOrWhiteSpace(wentWell)    ? null : wentWell.Trim(),
                    went_poorly  = string.IsNullOrWhiteSpace(wentPoorly)  ? null : wentPoorly.Trim(),
                    next_actions = string.IsNullOrWhiteSpace(nextActions) ? null : nextActions.Trim(),
                    updated_at   = DateTime.UtcNow,
                });

                var response = await http.PostAsync(url,
                    new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

                if (response.IsSuccessStatusCode)
                    SuccessMessage = "Retrospective saved.";
                else
                    ErrorMessage = "Something went wrong saving your retrospective — please try again.";
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }

            await LoadPactAsync(id, userId, accessToken);
            await LoadRetrospectiveAsync(id, userId, accessToken);
            await LoadReminderAsync(id, userId, accessToken);
            ComputeStats();
            return Page();
        }

        // ---- Reminder save/delete ------------------------------------------

        public async Task<IActionResult> OnPostSaveReminderAsync(
            string id,
            bool   enabled,
            string? frequencyId,
            string? reminderTime)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId      = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            UserTimezone = UserClock.FromSession(HttpContext);

            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            AllowRetro      = ent.AllowRetrospectives;
            AllowReminders  = ent.AllowReminders;

            if (!AllowReminders)
            {
                ErrorMessage = "Reminders are not available on your current plan.";
                await LoadPactAsync(id, userId, accessToken);
                await LoadRetrospectiveAsync(id, userId, accessToken);
                await LoadReminderAsync(id, userId, accessToken);
                ComputeStats();
                return Page();
            }

            // Validate frequency
            var validFrequencies = new[] { "daily", "on_scheduled_days", "one_hour_before" };
            var freq = validFrequencies.Contains(frequencyId) ? frequencyId : "daily";

            // Normalise time: default 08:00 if not provided or if frequency ignores it.
            var timeValue = freq == "one_hour_before" ? null
                : (string.IsNullOrWhiteSpace(reminderTime) ? "08:00" : reminderTime);

            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey",        _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");
                http.DefaultRequestHeaders.Add("Prefer",
                    "resolution=merge-duplicates,return=minimal");

                // Upsert on (pact_id, user_id) — one reminder per PACT per user.
                var url = $"{_supabaseUrl}/rest/v1/reminders"
                        + "?on_conflict=pact_id,user_id";

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    pact_id       = id,
                    user_id       = userId,
                    frequency_id  = freq,
                    reminder_time = timeValue,
                    is_active     = enabled,
                    updated_at    = DateTime.UtcNow,
                });

                var response = await http.PostAsync(url,
                    new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

                SuccessMessage = response.IsSuccessStatusCode
                    ? (enabled ? "Reminder saved." : "Reminder turned off.")
                    : "Something went wrong — please try again.";

                if (!response.IsSuccessStatusCode)
                    ErrorMessage = SuccessMessage;
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }

            await LoadPactAsync(id, userId, accessToken);
            await LoadRetrospectiveAsync(id, userId, accessToken);
            await LoadReminderAsync(id, userId, accessToken);
            ComputeStats();
            return Page();
        }

        // ---- Visibility save -----------------------------------------------

        public async Task<IActionResult> OnPostSaveVisibilityAsync(
            string id,
            string? visibility)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId      = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            UserTimezone = UserClock.FromSession(HttpContext);

            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            AllowRetro     = ent.AllowRetrospectives;
            AllowReminders = ent.AllowReminders;

            // Whitelist: only accept the three known values.
            var resolved = visibility switch
            {
                "partners_only" => "partners_only",
                "public"        => "public",
                _               => "private",
            };

            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey",        _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");
                http.DefaultRequestHeaders.Add("Prefer",        "return=minimal");

                var url  = $"{_supabaseUrl}/rest/v1/pacts?id=eq.{id}&user_id=eq.{userId}";
                var body = System.Text.Json.JsonSerializer.Serialize(new { visibility = resolved });
                var req  = new HttpRequestMessage(new HttpMethod("PATCH"), url)
                {
                    Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
                };
                var resp = await http.SendAsync(req);

                SuccessMessage = resp.IsSuccessStatusCode
                    ? "Visibility saved."
                    : "Could not save visibility — please try again.";

                if (!resp.IsSuccessStatusCode)
                    ErrorMessage = SuccessMessage;
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }

            await LoadPactAsync(id, userId, accessToken);
            await LoadRetrospectiveAsync(id, userId, accessToken);
            await LoadReminderAsync(id, userId, accessToken);
            ComputeStats();
            return Page();
        }

        // ---- Loaders -------------------------------------------------------

        private async Task LoadPactAsync(string pactId, string userId, string accessToken)
        {
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey",        _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");

                var url = $"{_supabaseUrl}/rest/v1/pacts" +
                          $"?select=id,title,frequency_value,status_id," +
                          $"start_date,completed_at,attribute_id,frequency_type_id," +
                          $"visibility," +
                          $"recuperatus_attributes(letter,full_name)," +
                          $"frequency_types(label)," +
                          $"pact_entries(id,entry_date,completed)" +
                          $"&id=eq.{pactId}" +
                          $"&user_id=eq.{userId}" +
                          $"&limit=1";

                var json = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<PactData>>(json);

                Pact = rows?.FirstOrDefault();
            }
            catch
            {
                Pact = null;
            }
        }

        private async Task LoadRetrospectiveAsync(string pactId, string userId, string accessToken)
        {
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey",        _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");

                var url = $"{_supabaseUrl}/rest/v1/retrospectives" +
                          $"?pact_id=eq.{pactId}" +
                          $"&user_id=eq.{userId}" +
                          $"&context=eq.end_of_pact" +
                          $"&limit=1";

                var json = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<RetrospectiveData>>(json);

                Retrospective = rows?.FirstOrDefault();
            }
            catch
            {
                Retrospective = null;
            }
        }

        private async Task LoadReminderAsync(string pactId, string userId, string accessToken)
        {
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey",        _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");

                var url = $"{_supabaseUrl}/rest/v1/reminders"
                        + $"?pact_id=eq.{pactId}"
                        + $"&user_id=eq.{userId}"
                        + $"&limit=1";

                var json = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<ReminderData>>(json);

                Reminder = rows?.FirstOrDefault();
            }
            catch
            {
                Reminder = null;
            }
        }

        private void ComputeStats()
        {
            if (Pact == null) return;

            var entries = Pact.Entries ?? new();
            CompletedDays = entries.Count(e => e.Completed);

            if (DateTime.TryParse(Pact.StartDate, out var startD)
                && Pact.CompletedAt.HasValue)
            {
                var endLocal = UserClock.LocalDateOf(Pact.CompletedAt.Value, UserTimezone);
                TotalDays = Math.Max(1, (int)(endLocal - startD).TotalDays + 1);
            }
            else
            {
                TotalDays = Math.Max(1, entries.Count);
            }

            CompletionRate = (int)Math.Round(CompletedDays * 100.0 / TotalDays);

            // Best streak
            var sorted = entries
                .Where(e => e.Completed)
                .Select(e => DateTime.TryParse(e.EntryDate, out var d) ? d : (DateTime?)null)
                .Where(d => d.HasValue)
                .Select(d => d!.Value)
                .OrderBy(d => d)
                .ToList();

            if (sorted.Count > 0)
            {
                var best = 1; var current = 1;
                for (int i = 1; i < sorted.Count; i++)
                {
                    if ((sorted[i] - sorted[i - 1]).Days == 1) { current++; if (current > best) best = current; }
                    else current = 1;
                }
                BestStreak = best;
            }
        }
    }
}
