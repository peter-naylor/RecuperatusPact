using Microsoft.AspNetCore.Mvc.RazorPages;
using RecuperatusPact.Services;

namespace RecuperatusPact.Pages
{
    public class PactPromiseModel : PageModel
    {
        private readonly EntitlementsService _entitlements;

        public bool IsSignedIn { get; set; }
        public string CurrentPlanId { get; set; } = "free";

        public PactPromiseModel(EntitlementsService entitlements)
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
            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            CurrentPlanId = ent.PlanId;
        }

        /// <summary>
        /// Route the page's "Make the Promise" CTAs to /take-promise for
        /// signed-in users, /register?plan=promise for everyone else,
        /// or just send them to the dashboard if they're already on
        /// Promise / Paid.
        /// </summary>
        public (string Href, string Label) PrimaryCta()
        {
            if (!IsSignedIn)
                return ("/register?plan=promise", "Make the PACT Promise");
            return CurrentPlanId switch
            {
                "promise" => ("/dashboard", "Back to your dashboard"),
                "paid"    => ("/dashboard", "Back to your dashboard"),
                _         => ("/take-promise", "Make the PACT Promise"),
            };
        }

        public (string Href, string Label) SecondaryCta()
        {
            if (!IsSignedIn)
                return ("/register", "Start free instead →");
            return ("/dashboard", "Stay on Free for now →");
        }
    }
}
