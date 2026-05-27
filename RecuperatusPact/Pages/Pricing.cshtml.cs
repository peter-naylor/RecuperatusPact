using Microsoft.AspNetCore.Mvc.RazorPages;
using RecuperatusPact.Services;

namespace RecuperatusPact.Pages
{
    public class PricingModel : PageModel
    {
        private readonly EntitlementsService _entitlements;

        public bool IsSignedIn { get; set; }
        public string DisplayName { get; set; } = "";
        public string CurrentPlanId { get; set; } = "free";

        public PricingModel(EntitlementsService entitlements)
        {
            _entitlements = entitlements;
        }

        public async Task OnGetAsync()
        {
            var userId = HttpContext.Session.GetString("user_id");
            var accessToken = HttpContext.Session.GetString("access_token");

            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(accessToken))
                return;

            IsSignedIn = true;
            DisplayName = HttpContext.Session.GetString("display_name") ?? "";

            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            CurrentPlanId = ent.PlanId;
        }

        // --- view helpers --------------------------------------------------

        public (string Href, string Label, bool IsDisabled) FreeCta()
        {
            if (!IsSignedIn)
                return ("/register", "Get started free", false);
            return ("/dashboard", "Go to dashboard", false);
        }

        public (string Href, string Label, bool IsDisabled) PromiseCta()
        {
            if (!IsSignedIn)
                return ("/register?plan=promise", "Make the PACT Promise", false);
            return CurrentPlanId switch
            {
                "promise" => ("/dashboard", "You're on the PACT Promise", true),
                "paid"    => ("/dashboard", "You're on the Paid plan",     true),
                _         => ("/take-promise", "Make the PACT Promise",   false),
            };
        }

        public (string Href, string Label, bool IsDisabled) PaidCta()
        {
            if (!IsSignedIn)
                return ("/register?plan=paid", "Get started", false);
            return CurrentPlanId switch
            {
                "paid"    => ("/dashboard", "You're on the Paid plan", true),
                "promise" => ("/checkout",  "Upgrade to Paid",         false),
                _         => ("/checkout",  "Get started",             false),
            };
        }
    }
}
