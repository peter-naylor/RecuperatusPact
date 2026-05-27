namespace RecuperatusPact
{
    /// <summary>
    /// Stripe configuration, loaded from appsettings.json / environment variables.
    ///
    /// To get these values:
    ///   SecretKey    — Stripe dashboard → Developers → API keys → Secret key
    ///                  Use sk_test_... for dev, sk_live_... for production.
    ///   WebhookSecret — Stripe dashboard → Developers → Webhooks → your endpoint → Signing secret
    ///                  For local dev, use the Stripe CLI:
    ///                    stripe listen --forward-to https://localhost:PORT/api/stripe/webhook
    ///                  The CLI prints a whsec_... secret to use while forwarding.
    ///   PriceId      — Stripe dashboard → Products → your $9/month price → Price ID (price_...)
    /// </summary>
    public class StripeSettings
    {
        public string SecretKey { get; set; } = "";
        public string WebhookSecret { get; set; } = "";
        public string PriceId { get; set; } = "";
    }
}
