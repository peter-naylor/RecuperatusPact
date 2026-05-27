using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace RecuperatusPact.Pages
{
    public class WaitlistModel : PageModel
    {
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;

        public string? ErrorMessage { get; set; }
        public string? SuccessMessage { get; set; }

        [BindProperty]
        public string Name { get; set; } = "";

        [BindProperty]
        public string Email { get; set; } = "";

        [BindProperty]
        public string Reason { get; set; } = "";

        [BindProperty]
        public string HealthJourney { get; set; } = "";

        public WaitlistModel(IOptions<SupabaseSettings> settings)
        {
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
        }

        public void OnGet() { }

        public async Task<IActionResult> OnPostAsync()
        {
            if (string.IsNullOrEmpty(Name) || string.IsNullOrEmpty(Email))
            {
                ErrorMessage = "Please fill in your name and email at minimum.";
                return Page();
            }

            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabaseKey}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    name = Name,
                    email = Email.ToLower().Trim(),
                    reason = Reason,
                    health_journey = HealthJourney
                });

                var content = new StringContent(
                    body, System.Text.Encoding.UTF8, "application/json");

                var response = await http.PostAsync(
                    $"{_supabaseUrl}/rest/v1/waitlist", content);

                if (response.IsSuccessStatusCode)
                {
                    SuccessMessage = "You're on the list!";
                }
                else
                {
                    var error = await response.Content.ReadAsStringAsync();
                    if (error.Contains("duplicate") || error.Contains("unique"))
                        ErrorMessage = "That email is already on the waitlist!";
                    else
                        ErrorMessage = "Something went wrong. Please try again.";
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }

            return Page();
        }
    }
}