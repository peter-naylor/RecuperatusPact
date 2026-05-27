namespace RecuperatusPact
{
    /// <summary>
    /// Cloudflare Turnstile credentials, bound from the "Turnstile" section
    /// of appsettings.json.
    ///
    /// SiteKey  — public key rendered into the HTML widget (safe to expose).
    /// SecretKey — private key used for server-side token verification only.
    ///
    /// Development test keys (always pass, never block):
    ///   SiteKey:   1x00000000000000000000AA
    ///   SecretKey: 1x0000000000000000000000000000000AA
    /// Get production keys at: https://dash.cloudflare.com → Turnstile → Add widget
    /// </summary>
    public class TurnstileSettings
    {
        public string SiteKey  { get; set; } = "";
        public string SecretKey { get; set; } = "";
    }
}
