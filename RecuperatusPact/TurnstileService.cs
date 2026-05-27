using Microsoft.Extensions.Options;
using System.Text.Json.Serialization;

namespace RecuperatusPact
{
    /// <summary>
    /// Verifies a Cloudflare Turnstile challenge token by calling the
    /// siteverify API.  Inject this as a scoped service in pages that
    /// render the widget.
    ///
    /// Returns true  — token is valid; let the request through.
    /// Returns false — token is missing, invalid, or the API call failed.
    ///
    /// Fails OPEN on network errors so a Cloudflare outage never blocks
    /// legitimate registrations.  If you prefer to fail closed (reject on
    /// any uncertainty), flip the catch return to false.
    /// </summary>
    public class TurnstileService
    {
        private readonly string     _secretKey;
        private readonly HttpClient _http;
        private readonly ILogger<TurnstileService> _logger;

        private const string SiteverifyUrl =
            "https://challenges.cloudflare.com/turnstile/v0/siteverify";

        public TurnstileService(
            IOptions<TurnstileSettings> settings,
            ILogger<TurnstileService> logger)
        {
            _secretKey = settings.Value.SecretKey;
            _logger    = logger;
            _http      = new HttpClient();
        }

        /// <summary>
        /// Validates a Turnstile challenge response token.
        /// </summary>
        /// <param name="token">The value of the cf-turnstile-response form field.</param>
        /// <param name="remoteIp">
        ///   The submitting user's IP (optional but recommended so Cloudflare
        ///   can tie the token to the right client).
        /// </param>
        public async Task<bool> VerifyAsync(string? token, string? remoteIp = null)
        {
            // If no secret key is configured (e.g. someone forgot to set it),
            // log a warning and pass through rather than blocking every user.
            if (string.IsNullOrEmpty(_secretKey))
            {
                _logger.LogWarning(
                    "TurnstileService: SecretKey is not configured — skipping verification.");
                return true;
            }

            if (string.IsNullOrEmpty(token))
            {
                _logger.LogInformation("TurnstileService: empty token rejected.");
                return false;
            }

            try
            {
                var fields = new List<KeyValuePair<string, string>>
                {
                    new("secret",   _secretKey),
                    new("response", token),
                };

                if (!string.IsNullOrEmpty(remoteIp))
                    fields.Add(new("remoteip", remoteIp));

                var content  = new FormUrlEncodedContent(fields);
                var response = await _http.PostAsync(SiteverifyUrl, content);
                var json     = await response.Content.ReadAsStringAsync();

                var result = System.Text.Json.JsonSerializer
                    .Deserialize<TurnstileResponse>(json);

                if (result?.Success != true)
                    _logger.LogInformation(
                        "TurnstileService: verification failed. Codes: {Codes}",
                        string.Join(", ", result?.ErrorCodes ?? Array.Empty<string>()));

                return result?.Success == true;
            }
            catch (Exception ex)
            {
                // Cloudflare API unreachable — fail open so legitimate users
                // are never blocked by an outage on Cloudflare's side.
                _logger.LogError(ex,
                    "TurnstileService: siteverify call failed — failing open.");
                return true;
            }
        }

        private class TurnstileResponse
        {
            [JsonPropertyName("success")]
            public bool Success { get; set; }

            [JsonPropertyName("error-codes")]
            public string[]? ErrorCodes { get; set; }
        }
    }
}
