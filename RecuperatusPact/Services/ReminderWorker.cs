using Microsoft.Extensions.Options;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Services
{
    /// <summary>
    /// Background service that sends scheduled PACT reminder emails.
    ///
    /// Every 30 minutes it:
    ///   1. Calls the get_due_reminders() Postgres function via RPC to get
    ///      reminders whose time-window has arrived (in each user's timezone)
    ///      and that haven't been sent yet today.
    ///   2. For 'on_scheduled_days' reminders, skips users who've already
    ///      hit their frequency target for the current period.
    ///   3. Sends each reminder email via EmailService.
    ///   4. Inserts a reminder_sends row so the reminder isn't sent again today.
    ///
    /// Uses the service-role key throughout so it can read across users and
    /// write to reminder_sends (which has no user-facing RLS policies).
    /// </summary>
    public class ReminderWorker : BackgroundService
    {
        private readonly IServiceProvider            _services;
        private readonly ILogger<ReminderWorker>    _logger;
        private readonly string                      _supabaseUrl;
        private readonly string                      _serviceKey;
        private readonly string                      _appBaseUrl;

        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(30);

        public ReminderWorker(
            IServiceProvider services,
            ILogger<ReminderWorker> logger,
            IOptions<SupabaseSettings> supabase,
            IOptions<AppSettings> app)
        {
            _services    = services;
            _logger      = logger;
            _supabaseUrl = supabase.Value.Url;
            _serviceKey  = supabase.Value.ServiceKey;
            _appBaseUrl  = app.Value.BaseUrl.TrimEnd('/');
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("ReminderWorker starting.");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ProcessDueRemindersAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "ReminderWorker: unhandled error during processing.");
                }

                await Task.Delay(PollInterval, stoppingToken);
            }

            _logger.LogInformation("ReminderWorker stopping.");
        }

        private async Task ProcessDueRemindersAsync(CancellationToken ct)
        {
            var candidates = await FetchDueRemindersAsync(ct);
            if (candidates.Count == 0) return;

            _logger.LogInformation(
                "ReminderWorker: {Count} reminder candidate(s) to evaluate.", candidates.Count);

            using var scope  = _services.CreateScope();
            var emailService = scope.ServiceProvider.GetRequiredService<EmailService>();
            var dashboardUrl = $"{_appBaseUrl}/dashboard";

            foreach (var r in candidates)
            {
                if (ct.IsCancellationRequested) break;

                // For 'on_scheduled_days': skip if user has already met their
                // frequency target for the current period.
                if (r.FrequencyId == "on_scheduled_days")
                {
                    var met = await HasMetPeriodTargetAsync(
                        r.PactId, r.FrequencyValue, r.FrequencyTypeId,
                        r.UserTimezone, ct);
                    if (met)
                    {
                        _logger.LogInformation(
                            "ReminderWorker: skipping {PactId} — period target already met.", r.PactId);
                        continue;
                    }
                }

                // Send the email.
                bool ok;
                string? errorMsg = null;
                try
                {
                    ok = await emailService.SendReminderEmailAsync(
                        r.UserEmail,
                        r.DisplayName,
                        r.PactTitle,
                        r.FrequencyId,
                        dashboardUrl);
                }
                catch (Exception ex)
                {
                    ok       = false;
                    errorMsg = ex.Message;
                    _logger.LogError(ex,
                        "ReminderWorker: exception sending reminder {ReminderId}.", r.ReminderId);
                }

                // Record the send (or failure) so we don't re-send today.
                await RecordSendAsync(r, ok, errorMsg, ct);

                if (ok)
                    _logger.LogInformation(
                        "ReminderWorker: sent reminder {ReminderId} → {Email}.",
                        r.ReminderId, r.UserEmail);
                else
                    _logger.LogWarning(
                        "ReminderWorker: failed reminder {ReminderId} → {Email}: {Error}.",
                        r.ReminderId, r.UserEmail, errorMsg ?? "SendEmailAsync returned false");
            }
        }

        // ---- Period-target check (on_scheduled_days only) -------------------

        /// <summary>
        /// Returns true if the user has already completed at least FrequencyValue
        /// entries for the PACT in the current period (day/week/month in their
        /// local timezone). If so, no reminder is needed today.
        /// </summary>
        private async Task<bool> HasMetPeriodTargetAsync(
            string pactId, int frequencyValue, string frequencyTypeId,
            string userTimezone, CancellationToken ct)
        {
            try
            {
                TimeZoneInfo tz;
                try { tz = TimeZoneInfo.FindSystemTimeZoneById(userTimezone); }
                catch { tz = TimeZoneInfo.Utc; }

                var localNow    = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
                var periodStart = frequencyTypeId?.ToLowerInvariant() switch
                {
                    "week"  => StartOfWeek(localNow.Date),
                    "month" => new DateTime(localNow.Year, localNow.Month, 1),
                    _       => localNow.Date   // "day" or anything else
                };

                var http = ServiceHttp();
                var url  = $"{_supabaseUrl}/rest/v1/pact_entries"
                         + $"?pact_id=eq.{pactId}"
                         + $"&entry_date=gte.{periodStart:yyyy-MM-dd}"
                         + $"&completed=eq.true"
                         + $"&select=id";

                var json  = await http.GetStringAsync(url, ct);
                var rows  = System.Text.Json.JsonSerializer
                    .Deserialize<List<IdRow>>(json);

                return (rows?.Count ?? 0) >= frequencyValue;
            }
            catch (Exception ex)
            {
                // If we can't check, send the reminder rather than silently skip it.
                _logger.LogWarning(ex,
                    "ReminderWorker: couldn't check period target for {PactId}; sending anyway.", pactId);
                return false;
            }
        }

        private static DateTime StartOfWeek(DateTime date)
        {
            // ISO week starts on Monday.
            var diff = (7 + (date.DayOfWeek - DayOfWeek.Monday)) % 7;
            return date.AddDays(-diff);
        }

        // ---- Supabase REST helpers -------------------------------------------

        private HttpClient ServiceHttp()
        {
            var http = new HttpClient();
            http.DefaultRequestHeaders.Add("apikey",        _serviceKey);
            http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_serviceKey}");
            return http;
        }

        private async Task<List<DueReminderRow>> FetchDueRemindersAsync(CancellationToken ct)
        {
            try
            {
                // Call the get_due_reminders() SECURITY DEFINER function via RPC.
                // Content-Type is set by StringContent — do NOT add it to DefaultRequestHeaders.
                var http = ServiceHttp();
                var url  = $"{_supabaseUrl}/rest/v1/rpc/get_due_reminders";
                var resp = await http.PostAsync(url,
                    new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
                    ct);

                if (!resp.IsSuccessStatusCode)
                {
                    var err = await resp.Content.ReadAsStringAsync(ct);
                    _logger.LogError(
                        "ReminderWorker: get_due_reminders() returned {Status}: {Body}",
                        (int)resp.StatusCode, err);
                    return new();
                }

                var json = await resp.Content.ReadAsStringAsync(ct);
                return System.Text.Json.JsonSerializer
                    .Deserialize<List<DueReminderRow>>(json)
                    ?? new();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ReminderWorker: failed to call get_due_reminders().");
                return new();
            }
        }

        private async Task RecordSendAsync(
            DueReminderRow r, bool success, string? error, CancellationToken ct)
        {
            try
            {
                TimeZoneInfo tz;
                try { tz = TimeZoneInfo.FindSystemTimeZoneById(r.UserTimezone); }
                catch { tz = TimeZoneInfo.Utc; }

                var localDate = DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz));

                var http = ServiceHttp();
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var url  = $"{_supabaseUrl}/rest/v1/reminder_sends";
                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    reminder_id = r.ReminderId,
                    user_id     = r.UserId,
                    sent_date   = localDate.ToString("yyyy-MM-dd"),
                    sent_at     = DateTime.UtcNow,
                    status      = success ? "sent" : "failed",
                    error       = error,
                });

                await http.PostAsync(url,
                    new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "ReminderWorker: failed to record send for reminder {ReminderId}.", r.ReminderId);
            }
        }

        // ---- DTOs ------------------------------------------------------------

        private class DueReminderRow
        {
            [JsonPropertyName("reminder_id")]
            public string ReminderId { get; set; } = "";

            [JsonPropertyName("pact_id")]
            public string PactId { get; set; } = "";

            [JsonPropertyName("user_id")]
            public string UserId { get; set; } = "";

            [JsonPropertyName("user_email")]
            public string UserEmail { get; set; } = "";

            [JsonPropertyName("display_name")]
            public string DisplayName { get; set; } = "";

            [JsonPropertyName("user_timezone")]
            public string UserTimezone { get; set; } = "UTC";

            [JsonPropertyName("pact_title")]
            public string PactTitle { get; set; } = "";

            [JsonPropertyName("frequency_value")]
            public int FrequencyValue { get; set; } = 1;

            [JsonPropertyName("frequency_type_id")]
            public string FrequencyTypeId { get; set; } = "day";

            [JsonPropertyName("frequency_id")]
            public string FrequencyId { get; set; } = "daily";
        }

        private class IdRow
        {
            [JsonPropertyName("id")]
            public string? Id { get; set; }
        }
    }
}
