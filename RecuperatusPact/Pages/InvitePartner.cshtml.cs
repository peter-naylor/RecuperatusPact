using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using RecuperatusPact.Services;
using Supabase;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class InvitePactInfo
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("visibility")]
        public string? Visibility { get; set; }

        [JsonPropertyName("recuperatus_attributes")]
        public ReportAttribute? Attribute { get; set; }
    }

    public class InvitePartnerModel : PageModel
    {
        private readonly Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;
        private readonly EmailService _emailService;
        private readonly EntitlementsService _entitlements;

        public string? ErrorMessage { get; set; }
        public string? SuccessMessage { get; set; }
        public InvitePactInfo? Pact { get; set; }

        // True when the PACT is set to Private -- the form is hidden and
        // invitations are blocked until the user changes visibility.
        public bool IsPactPrivate => Pact?.Visibility == "private"
                                  || string.IsNullOrEmpty(Pact?.Visibility);

        // Entitlement display
        public bool IsAtPartnerCap { get; set; }
        public int? MaxPartnersPerPact { get; set; }
        public int CurrentPartnerCount { get; set; }
        public string PlanDisplayName { get; set; } = "Free";

        [BindProperty]
        public string InviteeEmail { get; set; } = "";

        [BindProperty]
        public string PactId { get; set; } = "";


        public InvitePartnerModel(Client supabase,
            IOptions<SupabaseSettings> settings,
            EmailService emailService,
            EntitlementsService entitlements)
        {
            _supabase = supabase;
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
            _emailService = emailService;
            _entitlements = entitlements;
        }
        public async Task<IActionResult> OnGetAsync(string pactId)
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            PactId = pactId;
            await LoadPact(pactId, userId);
            await LoadPartnerEntitlementState(userId, accessToken, pactId);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");
            var displayName = HttpContext.Session.GetString("display_name") ?? "Someone";

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            // Load the PACT first so IsPactPrivate and cap checks have fresh data.
            await LoadPact(PactId, userId);

            // Block invites to private PACTs -- defensive re-check on POST
            // since the GET branch hides the form but a direct POST bypasses it.
            if (IsPactPrivate)
            {
                ErrorMessage = "This PACT is set to Private. Change visibility to Partners or Public before inviting an accountability partner.";
                return Page();
            }

            // Defensive re-check of the partner cap on POST (the GET branch
            // hides the form, but a direct POST would bypass that).
            await LoadPartnerEntitlementState(userId, accessToken, PactId);
            if (IsAtPartnerCap)
            {
                ErrorMessage =
                    $"This PACT is at the {MaxPartnersPerPact}-partner limit on the " +
                    $"{PlanDisplayName} plan. Make the PACT Promise for unlimited partners.";
                await LoadPact(PactId, userId);
                return Page();
            }

            if (string.IsNullOrEmpty(InviteeEmail))
            {
                ErrorMessage = "Please enter an email address.";
                await LoadPact(PactId, userId);
                return Page();
            }

            // Don't allow inviting yourself
            var myEmail = HttpContext.Session.GetString("email") ?? "";
            if (InviteeEmail.ToLower() == myEmail.ToLower())
            {
                ErrorMessage = "You cannot invite yourself as a partner.";
                await LoadPact(PactId, userId);
                return Page();
            }

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                // Load pact details first so we have the title for the email
                await LoadPact(PactId, userId);
                var pactTitle = Pact?.Title ?? "your PACT";


                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");

                // Check if invitee is already a registered user
                var userCheckUrl = $"{_supabaseUrl}/rest/v1/users" +
                    $"?select=id,email,display_name" +
                    $"&email=eq.{Uri.EscapeDataString(InviteeEmail)}";

                var userResponse = await http.GetStringAsync(userCheckUrl);
                var existingUsers = System.Text.Json.JsonSerializer
                    .Deserialize<List<InviteeUser>>(userResponse);

                string inviteLink;
                string inviteToken = "";

                if (existingUsers != null && existingUsers.Any())
                {
                    // Registered user -- create accountability_partners row directly
                    var existingUser = existingUsers.First();

                    var partnerUrl = $"{_supabaseUrl}/rest/v1/accountability_partners";
                    var partnerBody = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        pact_id = PactId,
                        inviter_id = userId,
                        invitee_id = existingUser.Id,
                        status_id = "pending"
                    });

                    var partnerContent = new StringContent(
                        partnerBody, System.Text.Encoding.UTF8, "application/json");
                    http.DefaultRequestHeaders.Add("Prefer", "return=minimal");
                    var partnerResponse = await http.PostAsync(partnerUrl, partnerContent);

                    if (!partnerResponse.IsSuccessStatusCode)
                    {
                        var error = await partnerResponse.Content.ReadAsStringAsync();
                        // Check for duplicate
                        if (error.Contains("duplicate") || error.Contains("unique"))
                        {
                            ErrorMessage = "This person has already been invited to this PACT.";
                        }
                        else
                        {
                            ErrorMessage = $"Could not send invite: {error}";
                        }
                        await LoadPact(PactId, userId);
                        return Page();
                    }

                    inviteLink = $"{Request.Scheme}://{Request.Host}/dashboard";
                }
                else
                {
                    // Not registered -- create pending_invite row
                    var pendingUrl = $"{_supabaseUrl}/rest/v1/pending_invites";
                    var pendingBody = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        pact_id = PactId,
                        inviter_id = userId,
                        invitee_email = InviteeEmail.ToLower()
                    });

                    var newHttp = new HttpClient();
                    newHttp.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                    newHttp.DefaultRequestHeaders.Add("Authorization",
                        $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                    newHttp.DefaultRequestHeaders.Add("Prefer", "return=representation");

                    var pendingContent = new StringContent(
                        pendingBody, System.Text.Encoding.UTF8, "application/json");
                    var pendingResponse = await newHttp.PostAsync(pendingUrl, pendingContent);

                    if (!pendingResponse.IsSuccessStatusCode)
                    {
                        var error = await pendingResponse.Content.ReadAsStringAsync();
                        if (error.Contains("duplicate") || error.Contains("unique"))
                        {
                            ErrorMessage = "This person has already been invited to this PACT.";
                        }
                        else
                        {
                            ErrorMessage = $"Could not send invite: {error}";
                        }
                        await LoadPact(PactId, userId);
                        return Page();
                    }

                    // Get the token from the response
                    var pendingResult = await pendingResponse.Content.ReadAsStringAsync();
                    var pendingInvites = System.Text.Json.JsonSerializer
                        .Deserialize<List<PendingInviteResult>>(pendingResult);
                    inviteToken = pendingInvites?.FirstOrDefault()?.Token ?? "";
                    inviteLink = $"{Request.Scheme}://{Request.Host}/accept-invite?token={inviteToken}";
                }

                // Send the appropriate email
                if (existingUsers != null && existingUsers.Any())
                {
                    var existingUser = existingUsers.First();
                    await _emailService.SendInviteToExistingUserAsync(
                        toEmail: InviteeEmail,
                        toName: existingUser.DisplayName ?? InviteeEmail,
                        inviterName: displayName,
                        pactTitle: pactTitle,
                        dashboardUrl: $"{Request.Scheme}://{Request.Host}/dashboard"
                    );
                }
                else
                {
                    await _emailService.SendInviteToNewUserAsync(
                        toEmail: InviteeEmail,
                        inviterName: displayName,
                        pactTitle: pactTitle,
                        acceptUrl: $"{Request.Scheme}://{Request.Host}/accept-invite?token={inviteToken}"
                    );
                }

                SuccessMessage = $"Invite sent to {InviteeEmail}!";
                await LoadPact(PactId, userId);
                return Page();
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                await LoadPact(PactId, userId);
                return Page();
            }
        }

        private async Task LoadPartnerEntitlementState(
            string userId, string accessToken, string pactId)
        {
            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            MaxPartnersPerPact = ent.MaxPartnersPerPact;
            PlanDisplayName = ent.PlanDisplayName;

            if (string.IsNullOrEmpty(pactId))
            {
                CurrentPartnerCount = 0;
                IsAtPartnerCap = false;
                return;
            }

            // Count existing non-declined partners on this pact by reading
            // the JSON array length (same reason as CreatePact: the
            // Content-Range header isn't reliably readable from
            // response.Headers in .NET, so counting rows directly is safer).
            // Pending and accepted invites both consume a slot -- declined /
            // cancelled shouldn't.
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");

                var url = $"{_supabaseUrl}/rest/v1/accountability_partners" +
                    $"?select=id" +
                    $"&pact_id=eq.{pactId}" +
                    $"&status_id=in.(pending,accepted)";
                var json = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<IdOnlyPartner>>(json);
                CurrentPartnerCount = rows?.Count ?? 0;
            }
            catch
            {
                // Fail closed.
                CurrentPartnerCount = MaxPartnersPerPact ?? int.MaxValue;
            }

            IsAtPartnerCap = ent.IsAtPartnerLimit(CurrentPartnerCount);
        }

        private class IdOnlyPartner
        {
            [JsonPropertyName("id")]
            public string? Id { get; set; }
        }

        private async Task LoadPact(string pactId, string userId)
        {
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken ?? _supabaseKey}");

                var url = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?select=id,title,visibility,recuperatus_attributes(letter,full_name)" +
                    $"&id=eq.{pactId}" +
                    $"&user_id=eq.{userId}";

                var response = await http.GetStringAsync(url);
                var pacts = System.Text.Json.JsonSerializer
                    .Deserialize<List<InvitePactInfo>>(response);
                Pact = pacts?.FirstOrDefault();
            }
            catch { }
        }
    }

    public class InviteeUser
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("email")]
        public string? Email { get; set; }

        [JsonPropertyName("display_name")]
        public string? DisplayName { get; set; }
    }

    public class PendingInviteResult
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("token")]
        public string? Token { get; set; }
    }
}
