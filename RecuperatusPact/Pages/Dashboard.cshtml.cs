using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using RecuperatusPact.Services;
using Supabase;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class PactEntry
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("entry_date")]
        public string? EntryDate { get; set; }

        [JsonPropertyName("completed")]
        public bool Completed { get; set; }

        [JsonPropertyName("updated_retrospectively")]
        public bool UpdatedRetrospectively { get; set; }
    }

    public class RecuperatusAttribute
    {
        [JsonPropertyName("letter")]
        public string? Letter { get; set; }

        [JsonPropertyName("full_name")]
        public string? FullName { get; set; }
    }

    public class FrequencyType
    {
        [JsonPropertyName("label")]
        public string? Label { get; set; }
    }

    public class PactPartner
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("status_id")]
        public string? StatusId { get; set; }

        [JsonPropertyName("users")]
        public PartnerUser? User { get; set; }
    }

    public class PactData
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("frequency_value")]
        public int FrequencyValue { get; set; }

        [JsonPropertyName("status_id")]
        public string? StatusId { get; set; }

        [JsonPropertyName("start_date")]
        public string? StartDate { get; set; }

        [JsonPropertyName("completed_at")]
        public DateTime? CompletedAt { get; set; }

        [JsonPropertyName("attribute_id")]
        public string? AttributeId { get; set; }

        [JsonPropertyName("frequency_type_id")]
        public string? FrequencyTypeId { get; set; }

        [JsonPropertyName("visibility")]
        public string? Visibility { get; set; }

        [JsonPropertyName("recuperatus_attributes")]
        public RecuperatusAttribute? Attribute { get; set; }

        [JsonPropertyName("frequency_types")]
        public FrequencyType? FrequencyType { get; set; }

        [JsonPropertyName("pact_entries")]
        public List<PactEntry>? Entries { get; set; }

        [JsonPropertyName("accountability_partners")]
        public List<PactPartner>? Partners { get; set; }

        public bool CheckedInToday { get; set; }
        public int CurrentStreak { get; set; }
        public List<bool?> WeekDays { get; set; } = new();

        // Computed for the Completed tab UI.
        public int CompletedDays { get; set; }
        public int TotalDays { get; set; }
        public int BestStreak { get; set; }
        public bool CanReopen { get; set; }
        public bool ReopenBlockedByCap { get; set; }
    }

    public class CompletePactRequest
    {
        [JsonPropertyName("pactId")]
        public string? PactId { get; set; }
    }

    public class CheckInRequest
    {
        [JsonPropertyName("pactId")]
        public string? PactId { get; set; }

        [JsonPropertyName("completed")]
        public bool Completed { get; set; }
    }

    public class RetroCheckInRequest
    {
        [JsonPropertyName("pactId")]
        public string? PactId { get; set; }

        [JsonPropertyName("entryDate")]
        public string? EntryDate { get; set; }

        [JsonPropertyName("completed")]
        public bool Completed { get; set; }
    }

    public class PartnerUser
    {
        [JsonPropertyName("display_name")]
        public string? DisplayName { get; set; }
    }

    public class AccountabilityPact
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("pact_id")]
        public string? PactId { get; set; }

        [JsonPropertyName("status_id")]
        public string? StatusId { get; set; }

        [JsonPropertyName("pacts")]
        public PactData? Pact { get; set; }

        [JsonPropertyName("users")]
        public PartnerUser? Inviter { get; set; }
    }

    public class DashboardModel : PageModel
    {
        private readonly Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;
        private readonly EntitlementsService _entitlements;

        // Per-request timezone, loaded from session in OnGetAsync. Used by
        // the various loaders + handlers so each method doesn't have to read
        // session itself.
        private string _userTimezone = "UTC";

        public string UserTimezone => _userTimezone;

        public List<PactData> MyPacts { get; set; } = new();
        public List<PactData> MyCompletedPacts { get; set; } = new();
        public List<AccountabilityPact> PartnerPacts { get; set; } = new();
        public int PendingInviteCount { get; set; }
        public string DisplayName { get; set; } = "";
        public string? ErrorMessage { get; set; }

        // Show a one-time welcome banner when Stripe redirects back after checkout.
        public bool ShowUpgradedBanner { get; set; }

        // Cancellation state — shown as a subtle notice on the dashboard so the
        // user is aware their plan will not renew.
        public bool CancelAtPeriodEnd { get; set; }
        public DateTime? CurrentPeriodEnd { get; set; }

        // Plan badge state (rendered in the strip near the top of the dashboard).
        public string CurrentPlanId { get; set; } = "free";
        public string PlanDisplayName { get; set; } = "Free";
        public int? MaxActivePacts { get; set; } = 2;
        public int? DaysUntilExpiry { get; set; }

        // True when the user is on the Free plan and has hit their active-PACT
        // limit. Used by the view to show an inline upgrade nudge next to the
        // New PACT button and the Add another PACT link, rather than letting
        // the user click through to CreatePact only to be turned away there.
        public bool AtPactCap => MaxActivePacts.HasValue
            && CurrentPlanId == "free"
            && MyPacts.Count >= MaxActivePacts.Value;

        public DashboardModel(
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

            DisplayName = HttpContext.Session.GetString("display_name") ?? "there";
            _userTimezone = UserClock.FromSession(HttpContext);
            ShowUpgradedBanner = Request.Query["upgraded"] == "true";

            // Load the plan badge state up-front so it shows even if the pacts
            // query later in the try block fails.
            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            CurrentPlanId = ent.PlanId;
            PlanDisplayName = ent.PlanDisplayName;
            MaxActivePacts = ent.MaxActivePacts;
            DaysUntilExpiry = ent.DaysUntilExpiry;
            CancelAtPeriodEnd = ent.CancelAtPeriodEnd;
            CurrentPeriodEnd = ent.CurrentPeriodEnd;

            try
            {
                await _supabase.Auth.SetSession(accessToken, accessToken);

                var today = UserClock.TodayIn(_userTimezone);
                var sevenDaysAgo = today.AddDays(-6);

                await LoadMyPacts(userId, sevenDaysAgo, today);
                await LoadMyCompletedPacts(userId);
                await LoadPartnerPacts(userId);

                // Reopen must respect the active-PACT cap — re-activating a
                // completed PACT is functionally equivalent to creating one.
                // If the user is already at their limit, mark the eligible
                // (within-24h) reopen candidates as blocked so the view can
                // disable the button and explain why.
                if (MaxActivePacts.HasValue && MyPacts.Count >= MaxActivePacts.Value)
                {
                    foreach (var p in MyCompletedPacts.Where(c => c.CanReopen))
                    {
                        p.CanReopen = false;
                        p.ReopenBlockedByCap = true;
                    }
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }

            return Page();
        }

        private async Task LoadMyPacts(string userId, DateTime sevenDaysAgo, DateTime today)
        {
            var url = $"{_supabaseUrl}/rest/v1/pacts" +
                $"?select=id,title,frequency_value,status_id,visibility," +
                $"recuperatus_attributes(letter,full_name)," +
                $"frequency_types(label)," +
                $"pact_entries(id,entry_date,completed,updated_retrospectively)," +
                $"accountability_partners(id,status_id,users!invitee_id(display_name))" +
                $"&user_id=eq.{userId}" +
                $"&status_id=eq.active" +
                $"&pact_entries.entry_date=gte.{sevenDaysAgo:yyyy-MM-dd}";

            var http = new HttpClient();
            http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
            http.DefaultRequestHeaders.Add("Authorization",
                $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");

            var response = await http.GetStringAsync(url);
            var pacts = System.Text.Json.JsonSerializer
                .Deserialize<List<PactData>>(response);

            if (pacts == null) return;

            foreach (var pact in pacts)
            {
                pact.CheckedInToday = pact.Entries?
                    .Any(e => e.EntryDate == today.ToString("yyyy-MM-dd")
                        && e.Completed) ?? false;

                pact.CurrentStreak = CalculateStreak(pact.Entries ?? new());
                pact.WeekDays = BuildWeekDays(pact.Entries ?? new(), today);
            }

            MyPacts = pacts;
        }

        private async Task LoadMyCompletedPacts(string userId)
        {
            // Completed PACTs power the Completed tab. We pull a richer
            // set of columns (start_date, completed_at, attribute_id,
            // frequency_type_id, visibility) than the active query because
            // the Completed tab shows date ranges and the Restart action
            // needs to clone the original config.
            var url = $"{_supabaseUrl}/rest/v1/pacts" +
                $"?select=id,title,frequency_value,status_id," +
                $"start_date,completed_at,attribute_id,frequency_type_id,visibility," +
                $"recuperatus_attributes(letter,full_name)," +
                $"frequency_types(label)," +
                $"pact_entries(id,entry_date,completed,updated_retrospectively)" +
                $"&user_id=eq.{userId}" +
                $"&status_id=eq.completed" +
                $"&order=completed_at.desc";

            var http = new HttpClient();
            http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
            http.DefaultRequestHeaders.Add("Authorization",
                $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");

            var response = await http.GetStringAsync(url);
            var pacts = System.Text.Json.JsonSerializer
                .Deserialize<List<PactData>>(response);

            if (pacts == null) return;

            foreach (var pact in pacts)
            {
                var entries = pact.Entries ?? new();
                pact.CompletedDays = entries.Count(e => e.Completed);

                // Total days from start_date to the day the PACT was completed.
                if (DateTime.TryParse(pact.StartDate, out var startD)
                    && pact.CompletedAt.HasValue)
                {
                    var endLocal = UserClock.LocalDateOf(
                        pact.CompletedAt.Value, _userTimezone);
                    pact.TotalDays = Math.Max(1,
                        (int)(endLocal - startD).TotalDays + 1);
                }
                else
                {
                    pact.TotalDays = entries.Count;
                }

                pact.BestStreak = CalculateBestStreak(entries);

                // Reopen affordance is available for 24 hours after completion.
                pact.CanReopen = pact.CompletedAt.HasValue
                    && (DateTime.UtcNow - pact.CompletedAt.Value.ToUniversalTime())
                        .TotalHours <= 24;
            }

            MyCompletedPacts = pacts;
        }

        private static int CalculateBestStreak(List<PactEntry> entries)
        {
            if (entries.Count == 0) return 0;

            var sorted = entries
                .Where(e => e.Completed)
                .Select(e => DateTime.TryParse(e.EntryDate, out var d) ? d : (DateTime?)null)
                .Where(d => d.HasValue)
                .Select(d => d!.Value)
                .OrderBy(d => d)
                .ToList();

            if (sorted.Count == 0) return 0;

            var best = 1;
            var current = 1;
            for (int i = 1; i < sorted.Count; i++)
            {
                if ((sorted[i] - sorted[i - 1]).Days == 1)
                {
                    current++;
                    if (current > best) best = current;
                }
                else
                {
                    current = 1;
                }
            }
            return best;
        }

        private async Task LoadPartnerPacts(string userId)
        {
            var url = $"{_supabaseUrl}/rest/v1/accountability_partners" +
                $"?select=id,pact_id,status_id," +
                $"pacts(id,title,frequency_value,status_id,completed_at," +
                $"recuperatus_attributes(letter,full_name)," +
                $"frequency_types(label)," +
                $"pact_entries(id,entry_date,completed))," +
                $"users!inviter_id(display_name)" +
                $"&invitee_id=eq.{userId}";

            var http = new HttpClient();
            http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
            http.DefaultRequestHeaders.Add("Authorization",
                $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");

            var response = await http.GetStringAsync(url);
            var partners = System.Text.Json.JsonSerializer
                .Deserialize<List<AccountabilityPact>>(response);

            if (partners == null) return;

            PendingInviteCount = partners.Count(p => p.StatusId == "pending");

            var today = UserClock.TodayIn(_userTimezone);
            foreach (var partner in partners.Where(p => p.StatusId == "accepted"))
            {
                if (partner.Pact != null)
                {
                    partner.Pact.CheckedInToday = partner.Pact.Entries?
                        .Any(e => e.EntryDate == today.ToString("yyyy-MM-dd")
                            && e.Completed) ?? false;
                    partner.Pact.CurrentStreak = CalculateStreak(
                        partner.Pact.Entries ?? new());
                    partner.Pact.WeekDays = BuildWeekDays(
                        partner.Pact.Entries ?? new(), today);
                }
            }

            PartnerPacts = partners;
        }

        private int CalculateStreak(List<PactEntry> entries)
        {
            var streak = 0;
            var checkDate = UserClock.TodayIn(_userTimezone);

            while (true)
            {
                var dateStr = checkDate.ToString("yyyy-MM-dd");
                var entry = entries.FirstOrDefault(e => e.EntryDate == dateStr);

                if (entry == null || !entry.Completed)
                    break;

                streak++;
                checkDate = checkDate.AddDays(-1);
            }

            return streak;
        }

        private List<bool?> BuildWeekDays(List<PactEntry> entries, DateTime today)
        {
            // Rolling 7-day window: index 0 = 6 days ago, index 6 = today.
            // Every slot has a real (non-null) value — view never renders "future" boxes.
            var days = new List<bool?>();
            var start = today.AddDays(-6);

            for (int i = 0; i < 7; i++)
            {
                var day = start.AddDays(i);
                var dateStr = day.ToString("yyyy-MM-dd");
                var entry = entries.FirstOrDefault(e => e.EntryDate == dateStr);
                days.Add(entry?.Completed ?? false);
            }

            return days;
        }

        public async Task<IActionResult> OnPostCompletePactAsync(
            [FromBody] CompletePactRequest request)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return new JsonResult(new { success = false, error = "Not logged in" });

            if (request == null || string.IsNullOrEmpty(request.PactId))
                return new JsonResult(new { success = false, error = "PactId missing" });

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                // Flip status to 'completed' and stamp completed_at. We
                // intentionally leave pact_entries and accountability_partners
                // untouched so history and partner relationships persist.
                var url = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?id=eq.{request.PactId}&user_id=eq.{userId}";

                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    status_id = "completed",
                    completed_at = DateTime.UtcNow,
                });

                var req = new HttpRequestMessage(new HttpMethod("PATCH"), url)
                {
                    Content = new StringContent(
                        body, System.Text.Encoding.UTF8, "application/json")
                };
                var response = await http.SendAsync(req);

                var responseBody = await response.Content.ReadAsStringAsync();
                return new JsonResult(new
                {
                    success = response.IsSuccessStatusCode,
                    error = response.IsSuccessStatusCode ? null : responseBody
                });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        public async Task<IActionResult> OnPostReopenPactAsync(
            [FromBody] CompletePactRequest request)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return new JsonResult(new { success = false, error = "Not logged in" });

            if (request == null || string.IsNullOrEmpty(request.PactId))
                return new JsonResult(new { success = false, error = "PactId missing" });

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                // Confirm the PACT is still within the 24-hour reopen window.
                // Server-side check so the client can't bypass by hand-crafting
                // a request.
                var checkUrl = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?select=id,status_id,completed_at" +
                    $"&id=eq.{request.PactId}" +
                    $"&user_id=eq.{userId}";

                var checkHttp = new HttpClient();
                checkHttp.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                checkHttp.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                var checkJson = await checkHttp.GetStringAsync(checkUrl);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<PactData>>(checkJson);
                var current = rows?.FirstOrDefault();

                if (current == null)
                    return new JsonResult(new { success = false,
                        error = "PACT not found." });

                if (current.StatusId != "completed")
                    return new JsonResult(new { success = false,
                        error = "Only completed PACTs can be reopened." });

                if (!current.CompletedAt.HasValue
                    || (DateTime.UtcNow - current.CompletedAt.Value.ToUniversalTime())
                        .TotalHours > 24)
                {
                    return new JsonResult(new { success = false,
                        error = "The 24-hour reopen window has passed." });
                }

                // Cap check — reopening is equivalent to creating an active
                // PACT, so it must respect the plan's max_active_pacts.
                // Defensive: the UI disables the button at cap, but a
                // hand-crafted POST would otherwise sneak past.
                var capCheckHttp = new HttpClient();
                capCheckHttp.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                capCheckHttp.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");

                var activeUrl = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?select=id&user_id=eq.{userId}&status_id=eq.active";
                var activeJson = await capCheckHttp.GetStringAsync(activeUrl);
                var activeRows = System.Text.Json.JsonSerializer
                    .Deserialize<List<PactIdRow>>(activeJson);
                var activeCount = activeRows?.Count ?? 0;

                var ent = await _entitlements.GetForUserAsync(userId, accessToken);
                if (ent.MaxActivePacts.HasValue
                    && activeCount >= ent.MaxActivePacts.Value)
                {
                    return new JsonResult(new {
                        success = false,
                        error = $"You're at the {ent.MaxActivePacts}-PACT limit on " +
                                $"the {ent.PlanDisplayName} plan. Complete or delete " +
                                "an active PACT first, or make the PACT Promise for " +
                                "unlimited PACTs."
                    });
                }

                // All clear — flip back to active and clear completed_at.
                var url = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?id=eq.{request.PactId}&user_id=eq.{userId}";

                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    status_id = "active",
                    completed_at = (DateTime?)null,
                });

                var req = new HttpRequestMessage(new HttpMethod("PATCH"), url)
                {
                    Content = new StringContent(
                        body, System.Text.Encoding.UTF8, "application/json")
                };
                var response = await http.SendAsync(req);

                var responseBody = await response.Content.ReadAsStringAsync();
                return new JsonResult(new
                {
                    success = response.IsSuccessStatusCode,
                    error = response.IsSuccessStatusCode ? null : responseBody
                });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        public async Task<IActionResult> OnPostDeletePactAsync(
            [FromBody] CompletePactRequest request)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return new JsonResult(new { success = false, error = "Not logged in" });

            if (request == null || string.IsNullOrEmpty(request.PactId))
                return new JsonResult(new { success = false, error = "PactId missing" });

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                // Hard delete. FK cascades from public.users → pacts mean
                // any pact_entries and accountability_partners rows linked
                // to this pact go with it automatically. RLS DELETE policy
                // (migration 008) restricts to rows where auth.uid() =
                // user_id, but we also pin the URL to the user_id as
                // belt-and-braces.
                var url = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?id=eq.{request.PactId}&user_id=eq.{userId}";

                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var response = await http.DeleteAsync(url);

                var responseBody = await response.Content.ReadAsStringAsync();
                return new JsonResult(new
                {
                    success = response.IsSuccessStatusCode,
                    error = response.IsSuccessStatusCode ? null : responseBody
                });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        public async Task<IActionResult> OnPostRestartPactAsync(
            [FromBody] CompletePactRequest request)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return new JsonResult(new { success = false, error = "Not logged in" });

            if (request == null || string.IsNullOrEmpty(request.PactId))
                return new JsonResult(new { success = false, error = "PactId missing" });

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                // Cap check: completed PACTs DON'T count against the limit,
                // but the new active PACT we're about to create does. Use
                // the entitlements service.
                // (We have to do the check here ourselves rather than
                // round-tripping through /create-pact because Restart is
                // a single-click action.)
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");

                var countUrl = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?select=id&user_id=eq.{userId}&status_id=eq.active";
                var countJson = await http.GetStringAsync(countUrl);
                var activePacts = System.Text.Json.JsonSerializer
                    .Deserialize<List<PactIdRow>>(countJson);
                var activeCount = activePacts?.Count ?? 0;

                // Load entitlements via the service-style approach. We need
                // max_active_pacts.
                var entUrl = $"{_supabaseUrl}/rest/v1/user_subscriptions" +
                    $"?select=plan_id,plans(max_active_pacts)" +
                    $"&user_id=eq.{userId}&status=eq.active&limit=1";
                var entJson = await http.GetStringAsync(entUrl);
                var entRows = System.Text.Json.JsonSerializer
                    .Deserialize<List<SubRow>>(entJson);
                var maxActive = entRows?.FirstOrDefault()?.Plan?.MaxActivePacts;

                if (maxActive.HasValue && activeCount >= maxActive.Value)
                {
                    return new JsonResult(new {
                        success = false,
                        error = $"You're at the {maxActive}-PACT limit. " +
                                "Make the PACT Promise for unlimited PACTs."
                    });
                }

                // Load the original PACT so we can clone its settings.
                var origUrl = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?select=title,frequency_value,attribute_id," +
                    $"frequency_type_id,visibility" +
                    $"&id=eq.{request.PactId}&user_id=eq.{userId}";
                var origJson = await http.GetStringAsync(origUrl);
                var origRows = System.Text.Json.JsonSerializer
                    .Deserialize<List<PactData>>(origJson);
                var orig = origRows?.FirstOrDefault();

                if (orig == null)
                    return new JsonResult(new { success = false,
                        error = "Original PACT not found." });

                // Insert a new active PACT with start_date = NZ today.
                var insertUrl = $"{_supabaseUrl}/rest/v1/pacts";
                var insertHttp = new HttpClient();
                insertHttp.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                insertHttp.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                insertHttp.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    user_id = userId,
                    title = orig.Title,
                    attribute_id = orig.AttributeId,
                    frequency_type_id = orig.FrequencyTypeId,
                    frequency_value = orig.FrequencyValue,
                    start_date = UserClock.TodayIn(
                        UserClock.FromSession(HttpContext)).ToString("yyyy-MM-dd"),
                    visibility = orig.Visibility ?? "private",
                    status_id = "active"
                });

                var response = await insertHttp.PostAsync(insertUrl,
                    new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

                var responseBody = await response.Content.ReadAsStringAsync();
                return new JsonResult(new
                {
                    success = response.IsSuccessStatusCode,
                    error = response.IsSuccessStatusCode ? null : responseBody
                });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        // Used by the cap check inside Restart.
        private class PactIdRow
        {
            [JsonPropertyName("id")]
            public string? Id { get; set; }
        }

        private class SubRow
        {
            [JsonPropertyName("plans")]
            public SubPlanRow? Plan { get; set; }
        }

        private class SubPlanRow
        {
            [JsonPropertyName("max_active_pacts")]
            public int? MaxActivePacts { get; set; }
        }

        public async Task<IActionResult> OnPostCheckInAsync(
            [FromBody] CheckInRequest request)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return new JsonResult(new { success = false, error = "Not logged in" });

            if (request == null || string.IsNullOrEmpty(request.PactId))
                return new JsonResult(new { success = false, error = "PactId missing" });

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                var today = UserClock.TodayIn(
                    UserClock.FromSession(HttpContext)).ToString("yyyy-MM-dd");
                var url = $"{_supabaseUrl}/rest/v1/pact_entries?on_conflict=pact_id,entry_date";

                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                http.DefaultRequestHeaders.Add("Prefer",
                    "resolution=merge-duplicates,return=minimal");

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    pact_id = request.PactId,
                    user_id = userId,
                    entry_date = today,
                    completed = request.Completed,
                    logged_at = DateTime.UtcNow,
                    updated_retrospectively = false
                });

                var content = new StringContent(
                    body, System.Text.Encoding.UTF8, "application/json");
                var response = await http.PostAsync(url, content);

                var responseBody = await response.Content.ReadAsStringAsync();
                return new JsonResult(new
                {
                    success = response.IsSuccessStatusCode,
                    error = response.IsSuccessStatusCode ? null : responseBody
                });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }

        public async Task<IActionResult> OnPostRetroCheckInAsync(
            [FromBody] RetroCheckInRequest request)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return new JsonResult(new { success = false, error = "Not logged in" });

            if (request == null || string.IsNullOrEmpty(request.PactId)
                || string.IsNullOrEmpty(request.EntryDate))
                return new JsonResult(new { success = false, error = "Missing data" });

            if (!DateTime.TryParse(request.EntryDate, out var entryDate))
                return new JsonResult(new { success = false, error = "Invalid date" });

            var nzToday = UserClock.TodayIn(UserClock.FromSession(HttpContext));

            if (entryDate >= nzToday)
                return new JsonResult(new
                {
                    success = false,
                    error = "Use the main check-in for today"
                });

            if (entryDate < nzToday.AddDays(-7))
                return new JsonResult(new
                {
                    success = false,
                    error = "Cannot log entries older than 7 days"
                });

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                var url = $"{_supabaseUrl}/rest/v1/pact_entries" +
                    $"?on_conflict=pact_id,entry_date";

                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                http.DefaultRequestHeaders.Add("Prefer",
                    "resolution=merge-duplicates,return=minimal");

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    pact_id = request.PactId,
                    user_id = userId,
                    entry_date = request.EntryDate,
                    completed = request.Completed,
                    logged_at = DateTime.UtcNow,
                    updated_retrospectively = true
                });

                var content = new StringContent(
                    body, System.Text.Encoding.UTF8, "application/json");
                var response = await http.PostAsync(url, content);

                var responseBody = await response.Content.ReadAsStringAsync();
                return new JsonResult(new
                {
                    success = response.IsSuccessStatusCode,
                    error = response.IsSuccessStatusCode ? null : responseBody
                });
            }
            catch (Exception ex)
            {
                return new JsonResult(new { success = false, error = ex.Message });
            }
        }
    }
}