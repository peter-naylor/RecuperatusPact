using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Supabase;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class PendingInviteInfo
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("invitee_email")]
        public string? InviteeEmail { get; set; }

        [JsonPropertyName("expires_at")]
        public string? ExpiresAt { get; set; }

        [JsonPropertyName("pacts")]
        public InvitePactInfo? Pact { get; set; }

        [JsonPropertyName("users")]
        public PartnerUser? Inviter { get; set; }
    }

    public class AcceptInviteModel : PageModel
    {
        private readonly Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;

        public string? ErrorMessage { get; set; }
        public string? InviteeEmail { get; set; }
        public string? PactTitle { get; set; }
        public string? InviterName { get; set; }
        public string? Token { get; set; }

        [BindProperty]
        public string DisplayName { get; set; } = "";

        [BindProperty]
        public string Email { get; set; } = "";

        [BindProperty]
        public string Password { get; set; } = "";

        [BindProperty]
        public string InviteToken { get; set; } = "";

        public AcceptInviteModel(Client supabase, IOptions<SupabaseSettings> settings)
        {
            _supabase = supabase;
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
        }

        public async Task<IActionResult> OnGetAsync(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                ErrorMessage = "Invalid invite link.";
                return Page();
            }

            Token = token;
            await LoadInviteDetails(token);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (string.IsNullOrEmpty(InviteToken))
            {
                ErrorMessage = "Invalid invite token.";
                return Page();
            }

            if (string.IsNullOrEmpty(DisplayName) ||
                string.IsNullOrEmpty(Email) ||
                string.IsNullOrEmpty(Password))
            {
                ErrorMessage = "Please fill in all fields.";
                Token = InviteToken;
                await LoadInviteDetails(InviteToken);
                return Page();
            }

            try
            {
                // Register the new user — the trigger will automatically
                // convert any pending invites for this email
                var session = await _supabase.Auth.SignUp(Email, Password,
                    new Supabase.Gotrue.SignUpOptions
                    {
                        Data = new Dictionary<string, object>
                        {
                            { "display_name", DisplayName }
                        }
                    });

                if (session?.User != null)
                {
                    return RedirectToPage("/Login",
                        new { message = "Account created! Please check your email to confirm your account, then sign in to see your accountability PACT." });
                }

                ErrorMessage = "Account created! Please sign in to continue.";
                return RedirectToPage("/Login",
                    new { message = "Account created! Please sign in." });
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Token = InviteToken;
                await LoadInviteDetails(InviteToken);
                return Page();
            }
        }

        private async Task LoadInviteDetails(string token)
        {
            try
            {
                // Use service key to read pending_invites since
                // the user isn't logged in yet
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabaseKey}");

                var url = $"{_supabaseUrl}/rest/v1/pending_invites" +
                    $"?select=id,invitee_email,expires_at," +
                    $"pacts(id,title,recuperatus_attributes(letter,full_name))," +
                    $"users!inviter_id(display_name)" +
                    $"&token=eq.{token}";

                var response = await http.GetStringAsync(url);
                var invites = System.Text.Json.JsonSerializer
                    .Deserialize<List<PendingInviteInfo>>(response);

                var invite = invites?.FirstOrDefault();

                if (invite == null)
                {
                    ErrorMessage = "This invite link is invalid or has expired.";
                    return;
                }

                // Check expiry
                if (DateTime.TryParse(invite.ExpiresAt, out var expiry)
                    && expiry < DateTime.UtcNow)
                {
                    ErrorMessage = "This invite link has expired. " +
                        "Please ask to be invited again.";
                    return;
                }

                InviteeEmail = invite.InviteeEmail;
                PactTitle = invite.Pact?.Title;
                InviterName = invite.Inviter?.DisplayName;
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }
    }
}