using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using RecuperatusPact.Services;
using Supabase;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class ReportEntry
    {
        [JsonPropertyName("entry_date")]
        public string? EntryDate { get; set; }

        [JsonPropertyName("completed")]
        public bool Completed { get; set; }

        [JsonPropertyName("updated_retrospectively")]
        public bool UpdatedRetrospectively { get; set; }
    }

    public class ReportAttribute
    {
        [JsonPropertyName("letter")]
        public string? Letter { get; set; }

        [JsonPropertyName("full_name")]
        public string? FullName { get; set; }
    }

    public class ReportFrequencyType
    {
        [JsonPropertyName("label")]
        public string? Label { get; set; }
    }

    public class ReportPact
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("start_date")]
        public string? StartDate { get; set; }

        [JsonPropertyName("status_id")]
        public string? StatusId { get; set; }

        [JsonPropertyName("completed_at")]
        public DateTime? CompletedAt { get; set; }

        [JsonPropertyName("frequency_value")]
        public int FrequencyValue { get; set; }

        [JsonPropertyName("frequency_types")]
        public ReportFrequencyType? FrequencyType { get; set; }

        [JsonPropertyName("recuperatus_attributes")]
        public ReportAttribute? Attribute { get; set; }

        [JsonPropertyName("pact_entries")]
        public List<ReportEntry>? Entries { get; set; }

        // Week stats
        public int WeekCompleted { get; set; }
        public int WeekExpected { get; set; }
        public int WeekBackdated { get; set; }
        public int CurrentStreak { get; set; }
        public int BestStreak { get; set; }
        public List<bool?> WeekDays { get; set; } = new();

        // All time stats
        public int TotalCompleted { get; set; }
        public int TotalExpected { get; set; }
        public int TotalBackdated { get; set; }
    }

    public class WeekSummary
    {
        public string WeekLabel { get; set; } = "";
        public int Completed { get; set; }
        public int Expected { get; set; }
        public double Rate => Expected > 0
            ? Math.Round((double)Completed / Expected * 100) : 0;
    }

    public class ReportsModel : PageModel
    {
        private readonly Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;
        private readonly EntitlementsService _entitlements;

        // Entitlement flags surfaced into the view
        public bool FullReports { get; set; } = false;
        public string PlanDisplayName { get; set; } = "Free";

        // Per-request user timezone, loaded from session in OnGetAsync.
        // Used in the various rate calculations and date conversions below.
        private string _userTimezone = "UTC";

        public List<ReportPact> Pacts { get; set; } = new();
        public List<WeekSummary> WeeklySummaries { get; set; } = new();
        public string DisplayName { get; set; } = "";
        public string? ErrorMessage { get; set; }

        // Week totals
        public int WeekTotalCheckins { get; set; }
        public int WeekTotalExpected { get; set; }
        public int WeekTotalBackdated { get; set; }
        public double WeekCompletionRate { get; set; }

        // 3 month totals
        public int MonthsTotalCheckins { get; set; }
        public double MonthsAvgCompletion { get; set; }
        public int MonthsTotalBackdated { get; set; }

        // All time totals
        public int AllTimeTotalCheckins { get; set; }
        public int AllTimeBestStreak { get; set; }
        public int AllTimeTotalBackdated { get; set; }

        public ReportsModel(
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
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            DisplayName = HttpContext.Session.GetString("display_name") ?? "there";
            _userTimezone = UserClock.FromSession(HttpContext);

            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            FullReports = ent.FullReports;
            PlanDisplayName = ent.PlanDisplayName;

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);
                await LoadReportData(userId);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }

            return Page();
        }

        private async Task LoadReportData(string userId)
        {
            var today = UserClock.TodayIn(_userTimezone);
            var threeMonthsAgo = today.AddMonths(-3);

            // Include both active and completed PACTs so finished work shows
            // up in All Time. The Reports view labels completed rows with a
            // small badge so users can tell them apart.
            var url = $"{_supabaseUrl}/rest/v1/pacts" +
                $"?select=id,title,start_date,status_id,completed_at," +
                $"frequency_value," +
                $"recuperatus_attributes(letter,full_name)," +
                $"frequency_types(label)," +
                $"pact_entries(entry_date,completed,updated_retrospectively)" +
                $"&user_id=eq.{userId}" +
                $"&status_id=in.(active,completed)" +
                $"&pact_entries.entry_date=gte.{threeMonthsAgo:yyyy-MM-dd}";

            var http = new HttpClient();
            http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
            http.DefaultRequestHeaders.Add("Authorization",
                $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");

            var response = await http.GetStringAsync(url);
            var pacts = System.Text.Json.JsonSerializer
                .Deserialize<List<ReportPact>>(response);

            if (pacts == null) return;

            // Map Sunday (DayOfWeek == 0) to 7 so weekStart lands on the prior Monday
            // rather than the *next* Monday.
            var dow = (int)today.DayOfWeek == 0 ? 7 : (int)today.DayOfWeek;
            var weekStart = today.AddDays(-dow + 1);
            var weekEnd = today;

            foreach (var pact in pacts)
            {
                var entries = pact.Entries ?? new();

                // Resolve the pact's start date — fall back to today if missing/invalid
                // (results in zero expected, which is the safe under-count).
                DateTime pactStart;
                if (!DateTime.TryParse(pact.StartDate, out pactStart))
                    pactStart = today;

                // If the PACT has been completed, cap the upper bound at the
                // completion date so the rate calc doesn't punish completed
                // PACTs by counting days that fell after they were closed.
                var pactEnd = today;
                if (pact.StatusId == "completed" && pact.CompletedAt.HasValue)
                {
                    var localCompletion = UserClock.LocalDateOf(
                        pact.CompletedAt.Value, _userTimezone);
                    if (localCompletion < pactEnd) pactEnd = localCompletion;
                }

                var freqLabel = pact.FrequencyType?.Label;
                var freqValue = pact.FrequencyValue;

                // Week stats
                var weekEntries = entries.Where(e =>
                {
                    if (!DateTime.TryParse(e.EntryDate, out var d)) return false;
                    return d >= weekStart && d <= weekEnd;
                }).ToList();

                pact.WeekCompleted = weekEntries.Count(e => e.Completed);
                // Only count expected check-ins from the later of (week start, pact start)
                // through the earlier of (week end, pact end). Completed PACTs that
                // ended before this week contribute zero to the week's expected count.
                var weekEffectiveStart = pactStart > weekStart ? pactStart : weekStart;
                var weekEffectiveEnd = pactEnd < weekEnd ? pactEnd : weekEnd;
                pact.WeekExpected = CalculateExpected(
                    freqLabel, freqValue, weekEffectiveStart, weekEffectiveEnd);
                pact.WeekBackdated = weekEntries
                    .Count(e => e.Completed && e.UpdatedRetrospectively);

                // Week day strip
                pact.WeekDays = new List<bool?>();
                for (int i = 0; i < 7; i++)
                {
                    var day = weekStart.AddDays(i);
                    if (day > today)
                    {
                        pact.WeekDays.Add(null);
                    }
                    else
                    {
                        var dateStr = day.ToString("yyyy-MM-dd");
                        var entry = entries
                            .FirstOrDefault(e => e.EntryDate == dateStr);
                        pact.WeekDays.Add(entry?.Completed ?? false);
                    }
                }

                // Streaks
                pact.CurrentStreak = CalculateStreak(entries, today);
                pact.BestStreak = CalculateBestStreak(entries);

                // All time stats — expected check-ins from pact start through
                // pact end (today for active pacts; completed_at for completed
                // ones), not entry count.
                pact.TotalCompleted = entries.Count(e => e.Completed);
                pact.TotalExpected = CalculateExpected(
                    freqLabel, freqValue, pactStart, pactEnd);
                pact.TotalBackdated = entries
                    .Count(e => e.Completed && e.UpdatedRetrospectively);
            }

            Pacts = pacts;

            // Week totals
            WeekTotalCheckins = pacts.Sum(p => p.WeekCompleted);
            WeekTotalExpected = pacts.Sum(p => p.WeekExpected);
            WeekTotalBackdated = pacts.Sum(p => p.WeekBackdated);
            WeekCompletionRate = WeekTotalExpected > 0
                ? Math.Round((double)WeekTotalCheckins / WeekTotalExpected * 100)
                : 0;

            // All time totals
            AllTimeTotalCheckins = pacts.Sum(p => p.TotalCompleted);
            AllTimeBestStreak = pacts.Max(p => p.BestStreak);
            AllTimeTotalBackdated = pacts.Sum(p => p.TotalBackdated);

            // Weekly summaries for bar chart (last 12 weeks)
            WeeklySummaries = new List<WeekSummary>();
            for (int w = 11; w >= 0; w--)
            {
                var wStart = weekStart.AddDays(-w * 7);
                var wEnd = wStart.AddDays(6);
                if (wEnd > today) wEnd = today;

                var wCompleted = pacts.Sum(p =>
                    (p.Entries ?? new()).Count(e =>
                    {
                        if (!DateTime.TryParse(e.EntryDate, out var d)) return false;
                        return d >= wStart && d <= wEnd && e.Completed;
                    }));

                // Expected = sum across pacts of expected check-ins in this week,
                // bounded by each pact's own start date (so weeks before a pact
                // existed don't inflate the denominator).
                var wExpected = pacts.Sum(p =>
                {
                    if (!DateTime.TryParse(p.StartDate, out var pStart)) return 0;
                    if (pStart > wEnd) return 0;
                    var effStart = pStart > wStart ? pStart : wStart;
                    return CalculateExpected(
                        p.FrequencyType?.Label, p.FrequencyValue, effStart, wEnd);
                });

                WeeklySummaries.Add(new WeekSummary
                {
                    WeekLabel = wStart.ToString("d MMM"),
                    Completed = wCompleted,
                    Expected = wExpected
                });
            }

            MonthsTotalCheckins = pacts.Sum(p => p.TotalCompleted);
            MonthsTotalBackdated = pacts.Sum(p => p.TotalBackdated);
            MonthsAvgCompletion = WeeklySummaries.Where(w => w.Expected > 0)
                .Select(w => w.Rate)
                .DefaultIfEmpty(0)
                .Average();
            MonthsAvgCompletion = Math.Round(MonthsAvgCompletion);
        }

        // Expected check-ins between startDate and endDate (inclusive), based on the
        // pact's frequency. Frequency label is the human-readable name from the
        // frequency_types table ("day" / "week" / "month"); unknown labels fall back
        // to daily so we never silently return 0 for a misconfigured pact.
        private static int CalculateExpected(
            string? freqLabel, int freqValue, DateTime startDate, DateTime endDate)
        {
            if (endDate < startDate) return 0;
            if (freqValue < 1) freqValue = 1;

            var label = (freqLabel ?? "day").Trim().ToLowerInvariant();
            var totalDays = (int)(endDate - startDate).TotalDays + 1;

            return label switch
            {
                "day" => totalDays * freqValue,
                // Any week touched by the range counts as a full opportunity to hit
                // the weekly target — partial weeks still owe the full freqValue.
                "week" => (int)Math.Ceiling(totalDays / 7.0) * freqValue,
                "month" => Math.Max(
                    1,
                    ((endDate.Year - startDate.Year) * 12)
                        + (endDate.Month - startDate.Month) + 1) * freqValue,
                _ => totalDays * freqValue,
            };
        }

        private int CalculateStreak(List<ReportEntry> entries, DateTime today)
        {
            var streak = 0;
            var checkDate = today;
            while (true)
            {
                var dateStr = checkDate.ToString("yyyy-MM-dd");
                var entry = entries.FirstOrDefault(e => e.EntryDate == dateStr);
                if (entry == null || !entry.Completed) break;
                streak++;
                checkDate = checkDate.AddDays(-1);
            }
            return streak;
        }

        private int CalculateBestStreak(List<ReportEntry> entries)
        {
            if (!entries.Any()) return 0;
            var sorted = entries
                .Where(e => e.Completed)
                .Select(e => DateTime.TryParse(e.EntryDate, out var d) ? d : (DateTime?)null)
                .Where(d => d.HasValue)
                .Select(d => d!.Value)
                .OrderBy(d => d)
                .ToList();

            if (!sorted.Any()) return 0;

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
    }
}