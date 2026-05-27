using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Options;
using RecuperatusPact.Services;
using Supabase;
using System.Text.Json.Serialization;

namespace RecuperatusPact.Pages
{
    public class AttributeOption
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("letter")]
        public string? Letter { get; set; }

        [JsonPropertyName("full_name")]
        public string? FullName { get; set; }

        [JsonPropertyName("sort_order")]
        public int SortOrder { get; set; }
    }

    public class FrequencyOption
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("label")]
        public string? Label { get; set; }

        [JsonPropertyName("sort_order")]
        public int SortOrder { get; set; }
    }

    public class CreatePactModel : PageModel
    {
        private readonly Client _supabase;
        private readonly string _supabaseUrl;
        private readonly string _supabaseKey;
        private readonly EntitlementsService _entitlements;

        public List<SelectListItem> AttributeOptions { get; set; } = new();
        public List<SelectListItem> FrequencyOptions { get; set; } = new();
        public string? ErrorMessage { get; set; }
        public string? SuccessMessage { get; set; }

        // Entitlement display
        public bool IsAtCap { get; set; }
        public int? MaxActivePacts { get; set; }
        public int CurrentActivePacts { get; set; }
        public string PlanDisplayName { get; set; } = "Free";

        [BindProperty]
        public string Title { get; set; } = "";

        [BindProperty]
        public string AttributeId { get; set; } = "";

        [BindProperty]
        public string FrequencyTypeId { get; set; } = "";

        [BindProperty]
        public int FrequencyValue { get; set; } = 1;

        // Default set in OnGetAsync from the user's session timezone.
        [BindProperty]
        public string StartDate { get; set; } = "";

        [BindProperty]
        public string? EndDate { get; set; }

        [BindProperty]
        public string Visibility { get; set; } = "private";

        public CreatePactModel(
            Client supabase,
            IOptions<SupabaseSettings> settings,
            EntitlementsService entitlements)
        {
            _supabase = supabase;
            _supabaseUrl = settings.Value.Url;
            _supabaseKey = settings.Value.AnonKey;
            _entitlements = entitlements;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            await LoadEntitlementState(userId, accessToken);
            await LoadDropdowns();

            // Default the start date to today in the user's timezone so the
            // first PACT entry lands on the date they expect.
            var tz = UserClock.FromSession(HttpContext);
            StartDate = UserClock.TodayIn(tz).ToString("yyyy-MM-dd");
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            var accessToken = HttpContext.Session.GetString("access_token");
            var refreshToken = HttpContext.Session.GetString("refresh_token") ?? "";
            var userId = HttpContext.Session.GetString("user_id");

            if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(userId))
                return RedirectToPage("/Login");

            // Re-check entitlements on POST so the cap can't be bypassed by
            // posting directly. The GET-time check is just for UX.
            await LoadEntitlementState(userId, accessToken);
            if (IsAtCap)
            {
                ErrorMessage = BuildCapMessage();
                await LoadDropdowns();
                return Page();
            }

            if (string.IsNullOrEmpty(Title))
            {
                ErrorMessage = "Please give your PACT a title.";
                await LoadDropdowns();
                return Page();
            }

            if (string.IsNullOrEmpty(FrequencyTypeId))
            {
                ErrorMessage = "Please select a frequency.";
                await LoadDropdowns();
                return Page();
            }

            try
            {
                await _supabase.Auth.SetSession(accessToken, refreshToken);

                var url = $"{_supabaseUrl}/rest/v1/pacts";

                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken}");
                http.DefaultRequestHeaders.Add("Prefer", "return=minimal");

                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    user_id = userId,
                    title = Title,
                    attribute_id = string.IsNullOrEmpty(AttributeId) ? null : AttributeId,
                    frequency_type_id = FrequencyTypeId,
                    frequency_value = FrequencyValue,
                    start_date = StartDate,
                    end_date = string.IsNullOrEmpty(EndDate) ? null : EndDate,
                    visibility = Visibility,
                    status_id = "active"
                });

                var content = new StringContent(
                    body, System.Text.Encoding.UTF8, "application/json");
                var response = await http.PostAsync(url, content);

                if (response.IsSuccessStatusCode)
                    return RedirectToPage("/Dashboard");

                var error = await response.Content.ReadAsStringAsync();
                ErrorMessage = $"Could not save PACT. {error}";
                await LoadDropdowns();
                return Page();
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                await LoadDropdowns();
                return Page();
            }
        }

        private async Task LoadEntitlementState(string userId, string accessToken)
        {
            var ent = await _entitlements.GetForUserAsync(userId, accessToken);
            MaxActivePacts = ent.MaxActivePacts;
            PlanDisplayName = ent.PlanDisplayName;

            // Count the user's currently-active pacts by selecting the ids and
            // counting the returned JSON array. We used to read the
            // Content-Range header with "Prefer: count=exact", but in .NET
            // that header lives on response.Content.Headers (not Headers) and
            // sometimes neither, leading to a silent zero and the cap never
            // tripping. Counting rows directly is foolproof for the small
            // numbers involved here.
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {accessToken}");

                var url = $"{_supabaseUrl}/rest/v1/pacts" +
                    $"?select=id&user_id=eq.{userId}&status_id=eq.active";
                var json = await http.GetStringAsync(url);
                var rows = System.Text.Json.JsonSerializer
                    .Deserialize<List<IdOnly>>(json);
                CurrentActivePacts = rows?.Count ?? 0;
            }
            catch
            {
                // If counting fails, fail closed: treat them as at cap so we
                // don't silently let unlimited creation through.
                CurrentActivePacts = MaxActivePacts ?? int.MaxValue;
            }

            IsAtCap = ent.IsAtPactLimit(CurrentActivePacts);
        }

        private class IdOnly
        {
            [JsonPropertyName("id")]
            public string? Id { get; set; }
        }

        private string BuildCapMessage()
        {
            var cap = MaxActivePacts?.ToString() ?? "your plan's";
            return $"You're at the {cap}-PACT limit on the {PlanDisplayName} plan. " +
                   $"Make the PACT Promise for 3 months of unlimited PACTs — free.";
        }

        private async Task LoadDropdowns()
        {
            try
            {
                var http = new HttpClient();
                http.DefaultRequestHeaders.Add("apikey", _supabaseKey);
                http.DefaultRequestHeaders.Add("Authorization",
                    $"Bearer {_supabase.Auth.CurrentSession?.AccessToken ?? _supabaseKey}");

                // Load attributes
                var attrUrl = $"{_supabaseUrl}/rest/v1/recuperatus_attributes" +
                    $"?select=id,letter,full_name,sort_order&order=sort_order.asc";
                var attrResponse = await http.GetStringAsync(attrUrl);
                var attributes = System.Text.Json.JsonSerializer
                    .Deserialize<List<AttributeOption>>(attrResponse);

                AttributeOptions = attributes?.Select(a => new SelectListItem
                {
                    Value = a.Id,
                    Text = $"{a.Letter} - {a.FullName}"
                }).ToList() ?? new();

                AttributeOptions.Insert(0, new SelectListItem
                {
                    Value = "",
                    Text = "Select a Recuperatus attribute (optional)"
                });

                // Load frequency types
                var freqUrl = $"{_supabaseUrl}/rest/v1/frequency_types" +
                    $"?select=id,label,sort_order&order=sort_order.asc";
                var freqResponse = await http.GetStringAsync(freqUrl);
                var frequencies = System.Text.Json.JsonSerializer
                    .Deserialize<List<FrequencyOption>>(freqResponse);

                FrequencyOptions = frequencies?.Select(f => new SelectListItem
                {
                    Value = f.Id,
                    Text = f.Label
                }).ToList() ?? new();

                FrequencyOptions.Insert(0, new SelectListItem
                {
                    Value = "",
                    Text = "Select frequency type"
                });
            }
            catch (Exception ex)
            {
                ErrorMessage = $"Could not load options: {ex.Message}";
            }
        }
    }
}