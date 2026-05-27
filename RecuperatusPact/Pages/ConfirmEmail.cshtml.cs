using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace RecuperatusPact.Pages
{
    public class ConfirmEmailModel : PageModel
    {
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;

        public string? ErrorMessage { get; set; }

        public ConfirmEmailModel(IOptions<SupabaseSettings> settings)
        {
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
        }

        public async Task OnGetAsync()
        {
            var tokenHash = Request.Query["token_hash"].ToString();
            var type = Request.Query["type"].ToString();

            if (string.IsNullOrEmpty(tokenHash))
            {
                ErrorMessage = "Invalid confirmation link. Please register again.";
                return;
            }

            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    token_hash = tokenHash,
                    type = string.IsNullOrEmpty(type) ? "email" : type
                });

                var content = new StringContent(
                    body, System.Text.Encoding.UTF8, "application/json");

                var response = await http.PostAsync(
                    $"{_supabaseUrl}/auth/v1/verify", content);

                if (!response.IsSuccessStatusCode)
                {
                    var error = await response.Content.ReadAsStringAsync();
                    ErrorMessage = $"Confirmation failed. Please try registering again. ({error})";
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }
    }
}