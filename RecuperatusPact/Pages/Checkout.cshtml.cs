using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Stripe.Checkout;

namespace RecuperatusPact.Pages
{
    /// <summary>
    /// Creates a Stripe Checkout session server-side and immediately redirects
    /// the user to Stripe's hosted payment page.
    ///
    /// Two entry points:
    ///   1. Logged-in user upgrades from /pricing or /dashboard.
    ///   2. New user who registered with plan=paid, confirmed email, and just
    ///      logged in — Login.cshtml.cs routes them here automatically.
    ///
    /// In both cases the user must be authenticated (session must have user_id).
    /// </summary>
    public class CheckoutModel : PageModel
    {
        private readonly StripeSettings _stripe;

        public string? ErrorMessage { get; set; }

        public CheckoutModel(IOptions<StripeSettings> stripeOptions)
        {
            _stripe = stripeOptions.Value;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var userId = HttpContext.Session.GetString("user_id");
            var email  = HttpContext.Session.GetString("email");

            if (string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login",
                    new { message = "Please sign in to continue to checkout." });

            if (string.IsNullOrEmpty(_stripe.SecretKey)
                || _stripe.SecretKey == "sk_test_REPLACE_ME")
            {
                ErrorMessage = "Stripe is not configured yet. " +
                    "Please add your API keys to appsettings.json.";
                return Page();
            }

            try
            {
                Stripe.StripeConfiguration.ApiKey = _stripe.SecretKey;

                var baseUrl = $"{Request.Scheme}://{Request.Host}";

                var options = new SessionCreateOptions
                {
                    PaymentMethodTypes = new List<string> { "card" },
                    LineItems = new List<SessionLineItemOptions>
                    {
                        new SessionLineItemOptions
                        {
                            Price    = _stripe.PriceId,
                            Quantity = 1,
                        }
                    },
                    Mode = "subscription",
                    // client_reference_id lets the webhook identify which user
                    // completed checkout — do not remove this.
                    ClientReferenceId = userId,
                    // Pre-fill the email on Stripe's form if we have it.
                    CustomerEmail = string.IsNullOrEmpty(email) ? null : email,
                    SuccessUrl = $"{baseUrl}/dashboard?upgraded=true",
                    CancelUrl  = $"{baseUrl}/pricing",
                };

                var service = new SessionService();
                var session = await service.CreateAsync(options);

                return Redirect(session.Url);
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Could not start checkout: {ex.Message}";
                return Page();
            }
        }
    }
}
