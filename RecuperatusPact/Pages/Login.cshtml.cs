using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using RecuperatusPact.Services;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class LoginModel : PageModel
    {
        private readonly Supabase.Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;
        private readonly EntitlementsService _entitlements;

        public string? ErrorMessage { get; set; }
        public string? SuccessMessage { get; set; }

        public LoginModel(
            Supabase.Client supabase,
            IOptions<SupabaseSettings> settings,
            EntitlementsService entitlements)
        {
            _supabase = supabase;
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
            _entitlements = entitlements;
        }

        public void OnGet(string? message)
        {
            if (!string.IsNullOrEmpty(message))
                SuccessMessage = message;
        }

        public async Task<IActionResult> OnPostAsync(string email, string password)
        {
            try
            {
                var session = await _supabase.Auth.SignIn(email, password);

                if (session?.User != null)
                {
                    // Store the access token in a session cookie
                    HttpContext.Session.SetString("access_token", session.AccessToken!);
                    HttpContext.Session.SetString("refresh_token", session.RefreshToken!);
                    HttpContext.Session.SetString("user_id", session.User.Id!);
                    HttpContext.Session.SetString("email", session.User.Email!);
                    HttpContext.Session.SetString("display_name",
                        session.User.UserMetadata?
                            .GetValueOrDefault("display_name")?.ToString() ?? email);

                    // Load the user's timezone from public.users so every
                    // subsequent page can read it via session without an
                    // extra DB round-trip. Falls back to UTC if anything
                    // goes wrong; /settings can fix it.
                    var tz = await ReadUserTimezone(
                        session.User.Id!, session.AccessToken!);
                    HttpContext.Session.SetString("timezone", tz);

                    var intendedPlan = session.User.UserMetadata?
                        .GetValueOrDefault("intended_plan")?.ToString();

                    // Promise signup: take them to the commitments page.
                    if (string.Equals(intendedPlan, "promise",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return Redirect("/take-promise");
                    }

                    // Paid signup: if they registered with plan=paid but haven't
                    // completed Stripe checkout yet (still on free), send them
                    // straight to the checkout page now that they're logged in.
                    if (string.Equals(intendedPlan, "paid",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        var ent = await _entitlements.GetForUserAsync(
                            session.User.Id, session.AccessToken);
                        if (ent.PlanId == "free")
                            return Redirect("/checkout");
                    }

                    return RedirectToPage("/Dashboard");
                }

                ErrorMessage = "Invalid email or password.";
                return Page();
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                return Page();
            }
        }

        private async Task<string> ReadUserTimezone(string userId, string accessToken)
        {
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {accessToken}");

                var url = $"{_supabaseUrl}/rest/v1/users" +
                    $"?select=timezone&id=eq.{userId}&limit=1";
                var json = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<TzRow>>(json);
                var tz = rows?.FirstOrDefault()?.Timezone;
                return string.IsNullOrWhiteSpace(tz) ? "UTC" : tz;
            }
            catch
            {
                return "UTC";
            }
        }

        private class TzRow
        {
            [JsonPropertyName("timezone")]
            public string? Timezone { get; set; }
        }
    }
}