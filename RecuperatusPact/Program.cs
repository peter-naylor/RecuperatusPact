using Microsoft.Extensions.Options;
using RecuperatusPact;
using RecuperatusPact.Services;
using Stripe;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages().AddSessionStateTempDataProvider();
builder.Services.AddScoped<Supabase.Client>(_ =>
    new Supabase.Client(
        builder.Configuration["Supabase:Url"],
        builder.Configuration["Supabase:AnonKey"],
        new Supabase.SupabaseOptions
        {
            AutoRefreshToken = true,
            AutoConnectRealtime = false
        }
    )
);
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromHours(8);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});
builder.Services.Configure<SupabaseSettings>(
    builder.Configuration.GetSection("Supabase"));
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
    });
builder.Services.Configure<ResendSettings>(
    builder.Configuration.GetSection("Resend"));
builder.Services.Configure<StripeSettings>(
    builder.Configuration.GetSection("Stripe"));
builder.Services.Configure<AppSettings>(
    builder.Configuration.GetSection("App"));
builder.Services.Configure<TurnstileSettings>(
    builder.Configuration.GetSection("Turnstile"));
builder.Services.AddScoped<TurnstileService>();
builder.Services.AddScoped<EmailService>();
builder.Services.AddSingleton<RecuperatusPact.Services.RegistrationRateLimiter>();
builder.Services.AddSingleton<RecuperatusPact.Services.DisposableEmailBlocklist>();
builder.Services.AddScoped<RecuperatusPact.Services.EntitlementsService>();
builder.Services.AddHostedService<RecuperatusPact.Services.JourneyEmailWorker>();
builder.Services.AddHostedService<RecuperatusPact.Services.ReminderWorker>();
var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles();

app.UseSession(); 

app.UseRouting();

app.UseAuthorization();

app.MapRazorPages();

// ---------------------------------------------------------------------------
// Stripe webhook endpoint
//
// Must read the raw request body before any middleware touches it so that
// Stripe's signature validation (ConstructEvent) works. This is why it lives
// here as a minimal API endpoint rather than a Razor Page.
//
// Events handled:
//   checkout.session.completed   — user paid; upsert a 'paid' subscription
//   customer.subscription.deleted — user cancelled; flip to cancelled + add free row
// ---------------------------------------------------------------------------
app.MapPost("/api/stripe/webhook", async (
    HttpRequest request,
    IOptions<StripeSettings> stripeOptions,
    IOptions<SupabaseSettings> supabaseOptions) =>
{
    var stripe   = stripeOptions.Value;
    var supabase = supabaseOptions.Value;

    var payload   = await new StreamReader(request.Body).ReadToEndAsync();
    var signature = request.Headers["Stripe-Signature"].ToString();

    Event stripeEvent;
    try
    {
        stripeEvent = EventUtility.ConstructEvent(
            payload, signature, stripe.WebhookSecret,
            throwOnApiVersionMismatch: false);
    }
    catch (StripeException ex)
    {
        // Signature mismatch — reject immediately.
        return Results.BadRequest($"Webhook signature validation failed: {ex.Message}");
    }

    // Helper: use the service role key so we can write paid subscription rows
    // (RLS migration 006 blocks anon-key inserts for plan_id = 'paid').
    HttpClient ServiceHttp()
    {
        var http = new HttpClient();
        http.DefaultRequestHeaders.Add("apikey",        supabase.ServiceKey);
        http.DefaultRequestHeaders.Add("Authorization", $"Bearer {supabase.ServiceKey}");
        return http;
    }

    async Task<bool> ExpireActiveSubscription(string userId)
    {
        var http = ServiceHttp();
        http.DefaultRequestHeaders.Add("Prefer", "return=minimal");
        var url  = $"{supabase.Url}/rest/v1/user_subscriptions" +
                   $"?user_id=eq.{userId}&status=eq.active";
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            status     = "cancelled",
            updated_at = DateTime.UtcNow,
        });
        var resp = await http.PatchAsync(url,
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        return resp.IsSuccessStatusCode;
    }

    async Task<bool> InsertSubscription(object row)
    {
        var http = ServiceHttp();
        http.DefaultRequestHeaders.Add("Prefer", "return=minimal");
        var url  = $"{supabase.Url}/rest/v1/user_subscriptions";
        var body = System.Text.Json.JsonSerializer.Serialize(row);
        var resp = await http.PostAsync(url,
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        return resp.IsSuccessStatusCode;
    }

    if (stripeEvent.Type == EventTypes.CheckoutSessionCompleted)
    {
        var session = stripeEvent.Data.Object as Stripe.Checkout.Session;
        var userId  = session?.ClientReferenceId;
        var subId   = session?.SubscriptionId;

        if (string.IsNullOrEmpty(userId))
            return Results.BadRequest("Missing client_reference_id on checkout session.");

        // Flip any existing active row to cancelled, then insert the paid row.
        await ExpireActiveSubscription(userId);
        await InsertSubscription(new
        {
            user_id                = userId,
            plan_id                = "paid",
            status                 = "active",
            started_at             = DateTime.UtcNow,
            expires_at             = (DateTime?)null,   // paid is open-ended
            source                 = "stripe",
            stripe_subscription_id = subId,
        });
    }
    else if (stripeEvent.Type == EventTypes.CustomerSubscriptionDeleted)
    {
        var subscription = stripeEvent.Data.Object as Stripe.Subscription;
        var stripeSubId  = subscription?.Id;

        if (string.IsNullOrEmpty(stripeSubId))
            return Results.BadRequest("Missing subscription ID on deletion event.");

        // Look up which user owns this subscription.
        var lookupHttp = ServiceHttp();
        var lookupUrl  = $"{supabase.Url}/rest/v1/user_subscriptions" +
                         $"?select=user_id&stripe_subscription_id=eq.{stripeSubId}" +
                         $"&status=eq.active&limit=1";
        var lookupJson = await lookupHttp.GetStringAsync(lookupUrl);
        var rows = System.Text.Json.JsonSerializer
            .Deserialize<List<WebhookUserRow>>(lookupJson);
        var userId = rows?.FirstOrDefault()?.UserId;

        if (string.IsNullOrEmpty(userId))
            return Results.Ok(); // Already cancelled or unknown — nothing to do.

        // Flip paid row to cancelled, restore a free row.
        await ExpireActiveSubscription(userId);
        await InsertSubscription(new
        {
            user_id    = userId,
            plan_id    = "free",
            status     = "active",
            started_at = DateTime.UtcNow,
            expires_at = (DateTime?)null,
            source     = "stripe",   // downgrade originated from Stripe cancellation
        });
    }

    return Results.Ok();
});

app.Run();

// DTO used only by the webhook handler above.
internal class WebhookUserRow
{
    [System.Text.Json.Serialization.JsonPropertyName("user_id")]
    public string? UserId { get; set; }
}
