using Microsoft.Extensions.Options;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Services
{
    /// <summary>
    /// Background service that drains the email_journey_sends queue.
    ///
    /// Every 30 minutes it:
    ///   1. Fetches all rows with status = 'pending' from Supabase.
    ///   2. Sends each email via EmailService.
    ///   3. Marks the row 'sent' (or 'failed' with an error message).
    ///
    /// The queue itself is populated by the pg_cron job
    /// queue_promise_journey_emails() that runs at 03:15 UTC each day.
    ///
    /// The worker uses the service-role key so it can write back to the
    /// table, which has no user-facing RLS policies.
    /// </summary>
    public class JourneyEmailWorker : BackgroundService
    {
        private readonly IServiceProvider   _services;
        private readonly ILogger<JourneyEmailWorker> _logger;
        private readonly string             _supabaseUrl;
        private readonly string             _serviceKey;
        private readonly string             _appBaseUrl;

        private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(30);

        public JourneyEmailWorker(
            IServiceProvider services,
            ILogger<JourneyEmailWorker> logger,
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
            _logger.LogInformation("JourneyEmailWorker starting.");

            // Run once immediately on startup, then on the polling interval.
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ProcessPendingAsync(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "JourneyEmailWorker: unhandled error during processing.");
                }

                await Task.Delay(PollInterval, stoppingToken);
            }

            _logger.LogInformation("JourneyEmailWorker stopping.");
        }

        private async Task ProcessPendingAsync(CancellationToken ct)
        {
            var pending = await FetchPendingAsync(ct);
            if (pending.Count == 0) return;

            _logger.LogInformation(
                "JourneyEmailWorker: processing {Count} pending sends.", pending.Count);

            // EmailService is scoped — create a scope per batch.
            using var scope        = _services.CreateScope();
            var emailService       = scope.ServiceProvider.GetRequiredService<EmailService>();
            var dashboardUrl       = $"{_appBaseUrl}/dashboard";

            foreach (var row in pending)
            {
                if (ct.IsCancellationRequested) break;

                bool ok;
                string? errorMsg = null;

                try
                {
                    ok = await emailService.SendPromiseJourneyEmailAsync(
                        row.UserEmail,
                        row.DisplayName,
                        row.StepId,
                        dashboardUrl);
                }
                catch (Exception ex)
                {
                    ok       = false;
                    errorMsg = ex.Message;
                    _logger.LogError(ex,
                        "JourneyEmailWorker: exception sending {StepId} to {Email}.",
                        row.StepId, row.UserEmail);
                }

                await MarkRowAsync(row.Id, ok, errorMsg, ct);

                if (ok)
                    _logger.LogInformation(
                        "JourneyEmailWorker: sent {StepId} → {Email}.", row.StepId, row.UserEmail);
                else
                    _logger.LogWarning(
                        "JourneyEmailWorker: failed {StepId} → {Email}: {Error}.",
                        row.StepId, row.UserEmail, errorMsg ?? "SendEmailAsync returned false");
            }
        }

        // ---- Supabase REST helpers ----------------------------------------

        private HttpClient ServiceHttp()
        {
            var http = new HttpClient();
            http.DefaultRequestHeaders.Add("apikey",        _serviceKey);
            http.DefaultRequestHeaders.Add("Authorization", $"Bearer {_serviceKey}");
            return http;
        }

        private async Task<List<PendingSendRow>> FetchPendingAsync(CancellationToken ct)
        {
            try
            {
                var http = ServiceHttp();
                var url  = $"{_supabaseUrl}/rest/v1/email_journey_sends"
                         + "?status=eq.pending"
                         + "&select=id,user_email,display_name,step_id"
                         + "&order=scheduled_for.asc"
                         + "&limit=100";

                var json = await http.GetStringAsync(url, ct);
                return System.Text.Json.JsonSerializer
                    .Deserialize<List<PendingSendRow>>(json)
                    ?? new List<PendingSendRow>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "JourneyEmailWorker: failed to fetch pending sends.");
                return new List<PendingSendRow>();
            }
        }

        private async Task MarkRowAsync(
            string rowId, bool success, string? error, CancellationToken ct)
        {
            try
            {
                var http = ServiceHttp();
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var url  = $"{_supabaseUrl}/rest/v1/email_journey_sends"
                         + $"?id=eq.{rowId}";

                object patch = success
                    ? new { status = "sent",   sent_at = DateTime.UtcNow }
                    : new { status = "failed", error   = error ?? "unknown" };

                var body = System.Text.Json.JsonSerializer.Serialize(patch);
                await http.PatchAsync(url,
                    new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "JourneyEmailWorker: failed to update row {RowId}.", rowId);
            }
        }

        // ---- DTOs ------------------------------------------------------------

        private class PendingSendRow
        {
            [JsonPropertyName("id")]
            public string Id { get; set; } = "";

            [JsonPropertyName("user_email")]
            public string UserEmail { get; set; } = "";

            [JsonPropertyName("display_name")]
            public string DisplayName { get; set; } = "";

            [JsonPropertyName("step_id")]
            public string StepId { get; set; } = "";
        }
    }
}
