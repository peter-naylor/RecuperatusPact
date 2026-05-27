using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Supabase;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class InviteItem
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("pact_id")]
        public string? PactId { get; set; }

        [JsonPropertyName("status_id")]
        public string? StatusId { get; set; }

        [JsonPropertyName("invited_at")]
        public string? InvitedAt { get; set; }

        [JsonPropertyName("pacts")]
        public InvitePactInfo? Pact { get; set; }

        [JsonPropertyName("users")]
        public PartnerUser? Inviter { get; set; }
    }

    public class RespondRequest
    {
        [JsonPropertyName("inviteId")]
        public string? InviteId { get; set; }

        [JsonPropertyName("response")]
        public string? Response { get; set; }
    }

    public class InvitesModel : PageModel
    {
        private readonly Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;

        public List<InviteItem> PendingInvites { get; set; } = new();
        public List<InviteItem> PreviousInvites { get; set; } = new();
        public string? ErrorMessage { get; set; }
        public string? SuccessMessage { get; set; }

        public InvitesModel(Client supabase, IOptions<SupabaseSettings> settings)
        {
            _supabase = supabase;
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            try
            {
                await LoadInvites(userId, accessToken);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }

            return Page();
        }

        public async Task<IActionResult> OnPostRespondAsync(
            [FromBody] RespondRequest request)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return new JsonResult(new { success = false, error = "Not logged in" });

            if (request == null || string.IsNullOrEmpty(request.InviteId))
                return new JsonResult(new { success = false, error = "Missing invite ID" });

            try
            {
                var newStatus = request.Response == "accept" ? "accepted" : "declined";

                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {accessToken}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                string body;
                if (newStatus == "accepted")
                {
                    body = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        status_id = newStatus,
                        accepted_at = DateTime.UtcNow.ToString("o")
                    });
                }
                else
                {
                    body = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        status_id = newStatus
                    });
                }

                var content = new StringContent(
                    body, System.Text.Encoding.UTF8, "application/json");

                var url = $"{_supabaseUrl}/rest/v1/accountability_partners" +
                    $"?id=eq.{request.InviteId}" +
                    $"&invitee_id=eq.{userId}";

                var patchRequest = new HttpRequestMessage(
                    new HttpMethod("PATCH"), url)
                {
                    Content = content
                };

                var patchResponse = await http.SendAsync(patchRequest);
                var patchBody = await patchResponse.Content.ReadAsStringAsync();

                return new JsonResult(new
                {
                    success = patchResponse.IsSuccessStatusCode,
                    status = (int)patchResponse.StatusCode,
                    body = patchBody,
                    inviteId = request.InviteId,
                    userId = userId,
                    url = url
                });
            }
            catch (Exception ex)
            {
                return new JsonResult(new
                {
                    success = false,
                    error = ex.Message
                });
            }
        }

        private async Task LoadInvites(string userId, string accessToken)
        {
            var http = new HttpClient();
            http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
            http.DefaultRequestHeaders.Add("Authorization",
                $"Bearer {accessToken}");

            var url = $"{_supabaseUrl}/rest/v1/accountability_partners" +
                $"?select=id,status_id,invited_at,pact_id," +
                $"users!inviter_id(display_name)" +
                $"&invitee_id=eq.{userId}" +
                $"&order=invited_at.desc";

            var response = await http.GetStringAsync(url);

            var invites = System.Text.Json.JsonSerializer
                .Deserialize<List<InviteItem>>(response);

            if (invites == null) return;

            foreach (var invite in invites)
            {
                if (string.IsNullOrEmpty(invite.PactId)) continue;

                var pactUrl = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?select=id,title,recuperatus_attributes(letter,full_name)" +
                    $"&id=eq.{invite.PactId}";

                var pactResponse = await http.GetStringAsync(pactUrl);
                var pacts = System.Text.Json.JsonSerializer
                    .Deserialize<List<InvitePactInfo>>(pactResponse);
                invite.Pact = pacts?.FirstOrDefault();
            }

            PendingInvites = invites
                .Where(i => i.StatusId == "pending")
                .ToList();

            PreviousInvites = invites
                .Where(i => i.StatusId != "pending")
                .ToList();
        }
    }
}