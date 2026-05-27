using Microsoft.Extensions.Options;

namespace RecuperatusPact
{
    public class EmailService
    {
        private readonly ResendSettings _settings;
        private readonly HttpClient _http;

        public EmailService(IOptions<ResendSettings> settings)
        {
            _settings = settings.Value;
            _http = new HttpClient();
            _http.DefaultRequestHeaders.Add("Authorization",
                $"Bearer {_settings.ApiKey}");
        }

        public async Task<bool> SendInviteToExistingUserAsync(
            string toEmail,
            string toName,
            string inviterName,
            string pactTitle,
            string dashboardUrl)
        {
            var html = $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'/>
  <style>
    body {{ font-family: 'Segoe UI', sans-serif; background: #f4f4f8; margin: 0; padding: 2rem; }}
    .card {{ background: white; border-radius: 12px; max-width: 480px; margin: 0 auto; overflow: hidden; }}
    .header {{ background: #3333CC; padding: 2rem; text-align: center; }}
    .header h1 {{ color: #E8C84A; font-size: 1.4rem; margin: 0; }}
    .body {{ padding: 2rem; }}
    .body p {{ color: #333; line-height: 1.6; margin-bottom: 1rem; }}
    .pact-box {{ background: #f7f7ff; border: 1px solid #e0e0f0; border-radius: 8px; padding: 1rem; margin: 1.5rem 0; }}
    .pact-box p {{ margin: 0; color: #555; font-size: 0.9rem; }}
    .pact-box strong {{ color: #3333CC; font-size: 1rem; }}
    .btn {{ display: inline-block; background: #3333CC; color: white; text-decoration: none; padding: 0.75rem 2rem; border-radius: 8px; font-size: 1rem; margin: 1rem 0; }}
    .footer {{ padding: 1rem 2rem; background: #f7f7ff; text-align: center; font-size: 0.75rem; color: #999; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='header'>
      <h1>Recuperatus PACT</h1>
    </div>
    <div class='body'>
      <p>Hi {toName},</p>
      <p><strong>{inviterName}</strong> has invited you to be their accountability partner on Recuperatus PACT.</p>
      <div class='pact-box'>
        <p>PACT</p>
        <strong>{pactTitle}</strong>
      </div>
     <p>As their partner you'll be able to see their progress and help keep them on track.</p>
<p>Click below to accept or decline the invitation.</p>
<a href='{dashboardUrl}' class='btn'>View &amp; respond to invite</a>
      <p style='font-size:0.85rem; color:#666;'>
        You can accept or decline this invite from your dashboard.
      </p>
    </div>
    <div class='footer'>
      <p>Recuperatus PACT — Don't wait for a diagnosis to start living well.</p>
      <p>recuperatus.com</p>
    </div>
  </div>
</body>
</html>";

            return await SendEmailAsync(toEmail,
                $"{inviterName} wants you as their accountability partner", html);
        }

        public async Task<bool> SendInviteToNewUserAsync(
            string toEmail,
            string inviterName,
            string pactTitle,
            string acceptUrl)
        {
            var html = $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'/>
  <style>
    body {{ font-family: 'Segoe UI', sans-serif; background: #f4f4f8; margin: 0; padding: 2rem; }}
    .card {{ background: white; border-radius: 12px; max-width: 480px; margin: 0 auto; overflow: hidden; }}
    .header {{ background: #3333CC; padding: 2rem; text-align: center; }}
    .header h1 {{ color: #E8C84A; font-size: 1.4rem; margin: 0; }}
    .header p {{ color: rgba(255,255,255,0.7); margin: 0.5rem 0 0; font-size: 0.9rem; }}
    .body {{ padding: 2rem; }}
    .body p {{ color: #333; line-height: 1.6; margin-bottom: 1rem; }}
    .pact-box {{ background: #f7f7ff; border: 1px solid #e0e0f0; border-radius: 8px; padding: 1rem; margin: 1.5rem 0; }}
    .pact-box p {{ margin: 0; color: #555; font-size: 0.9rem; }}
    .pact-box strong {{ color: #3333CC; font-size: 1rem; }}
    .btn {{ display: inline-block; background: #3333CC; color: white; text-decoration: none; padding: 0.75rem 2rem; border-radius: 8px; font-size: 1rem; margin: 1rem 0; }}
    .tagline {{ background: #f7f7ff; border-left: 3px solid #E8C84A; padding: 0.75rem 1rem; margin: 1.5rem 0; font-style: italic; color: #555; font-size: 0.9rem; }}
    .footer {{ padding: 1rem 2rem; background: #f7f7ff; text-align: center; font-size: 0.75rem; color: #999; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='header'>
      <h1>Recuperatus PACT</h1>
      <p>Build great habits. Together.</p>
    </div>
    <div class='body'>
      <p>Hi there,</p>
      <p><strong>{inviterName}</strong> is using Recuperatus PACT to build healthy habits and wants you as their accountability partner.</p>
      <div class='pact-box'>
        <p>Their PACT</p>
        <strong>{pactTitle}</strong>
      </div>
      <div class='tagline'>
        You don't need to wait for a diagnosis to start living well. 
        Recuperatus PACT helps anyone build the habits that matter.
      </div>
      <p>Create your free account and accept the invite — it takes less than a minute.</p>
      <a href='{acceptUrl}' class='btn'>Accept invite &amp; join free</a>
      <p style='font-size:0.8rem; color:#999;'>
        This invite expires in 14 days. If you didn't expect this email you can safely ignore it.
      </p>
    </div>
    <div class='footer'>
      <p>Recuperatus PACT — Don't wait for a diagnosis to start living well.</p>
      <p>recuperatus.com</p>
    </div>
  </div>
</body>
</html>";

            return await SendEmailAsync(toEmail,
                $"{inviterName} wants you as their accountability partner", html);
        }

        // -----------------------------------------------------------------------
        // Promise journey emails
        // -----------------------------------------------------------------------
        //
        // stepId is one of: day_07 | day_21 | day_30 | day_60 | day_89
        // displayName is the user's chosen name (falls back to email in the DB).
        // dashboardUrl is the absolute URL to the user's dashboard, e.g.
        //   https://recuperatus.com/dashboard
        //
        public async Task<bool> SendPromiseJourneyEmailAsync(
            string toEmail,
            string displayName,
            string stepId,
            string dashboardUrl)
        {
            return stepId switch
            {
                "day_07" => await SendDay07EmailAsync(toEmail, displayName, dashboardUrl),
                "day_21" => await SendDay21EmailAsync(toEmail, displayName, dashboardUrl),
                "day_30" => await SendDay30EmailAsync(toEmail, displayName, dashboardUrl),
                "day_60" => await SendDay60EmailAsync(toEmail, displayName, dashboardUrl),
                "day_89" => await SendDay89EmailAsync(toEmail, displayName, dashboardUrl),
                _        => false,
            };
        }

        // -- Day 7 : encouragement -------------------------------------------

        private async Task<bool> SendDay07EmailAsync(
            string toEmail, string displayName, string dashboardUrl)
        {
            var html = $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'/>
  <style>
    body {{ font-family: 'Segoe UI', sans-serif; background: #f4f4f8; margin: 0; padding: 2rem; }}
    .card {{ background: white; border-radius: 12px; max-width: 480px; margin: 0 auto; overflow: hidden; }}
    .header {{ background: #3333CC; padding: 2rem; text-align: center; }}
    .header h1 {{ color: #E8C84A; font-size: 1.4rem; margin: 0; }}
    .header p  {{ color: rgba(255,255,255,0.75); margin: 0.4rem 0 0; font-size: 0.9rem; }}
    .body {{ padding: 2rem; }}
    .body p {{ color: #333; line-height: 1.6; margin-bottom: 1rem; }}
    .milestone {{ background: #f0f0ff; border-left: 4px solid #E8C84A; border-radius: 0 8px 8px 0;
                  padding: 1rem 1.25rem; margin: 1.5rem 0; }}
    .milestone p {{ margin: 0; color: #3333CC; font-weight: 600; font-size: 1rem; }}
    .btn {{ display: inline-block; background: #3333CC; color: white; text-decoration: none;
            padding: 0.75rem 2rem; border-radius: 8px; font-size: 1rem; margin: 1rem 0; }}
    .footer {{ padding: 1rem 2rem; background: #f7f7ff; text-align: center;
               font-size: 0.75rem; color: #999; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='header'>
      <h1>Recuperatus PACT</h1>
      <p>Your Promise journey</p>
    </div>
    <div class='body'>
      <p>Hi {displayName},</p>
      <div class='milestone'><p>🗓 One week in — day 7 of 90</p></div>
      <p>You made a Promise a week ago and you're still here. That matters more than it sounds — most people abandon new habits before the end of the first week.</p>
      <p>Pop into your dashboard, log how things are going, and give yourself credit for showing up.</p>
      <a href='{dashboardUrl}' class='btn'>View my dashboard</a>
      <p style='font-size:0.85rem; color:#666;'>
        83 days to go. One check-in at a time.
      </p>
    </div>
    <div class='footer'>
      <p>Recuperatus PACT — Don't wait for a diagnosis to start living well.</p>
      <p>recuperatus.com</p>
    </div>
  </div>
</body>
</html>";

            return await SendEmailAsync(toEmail,
                "One week in — how is your PACT going?", html);
        }

        // -- Day 21 : encouragement + habit science --------------------------

        private async Task<bool> SendDay21EmailAsync(
            string toEmail, string displayName, string dashboardUrl)
        {
            var html = $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'/>
  <style>
    body {{ font-family: 'Segoe UI', sans-serif; background: #f4f4f8; margin: 0; padding: 2rem; }}
    .card {{ background: white; border-radius: 12px; max-width: 480px; margin: 0 auto; overflow: hidden; }}
    .header {{ background: #3333CC; padding: 2rem; text-align: center; }}
    .header h1 {{ color: #E8C84A; font-size: 1.4rem; margin: 0; }}
    .header p  {{ color: rgba(255,255,255,0.75); margin: 0.4rem 0 0; font-size: 0.9rem; }}
    .body {{ padding: 2rem; }}
    .body p {{ color: #333; line-height: 1.6; margin-bottom: 1rem; }}
    .milestone {{ background: #f0f0ff; border-left: 4px solid #E8C84A; border-radius: 0 8px 8px 0;
                  padding: 1rem 1.25rem; margin: 1.5rem 0; }}
    .milestone p {{ margin: 0; color: #3333CC; font-weight: 600; font-size: 1rem; }}
    .btn {{ display: inline-block; background: #3333CC; color: white; text-decoration: none;
            padding: 0.75rem 2rem; border-radius: 8px; font-size: 1rem; margin: 1rem 0; }}
    .footer {{ padding: 1rem 2rem; background: #f7f7ff; text-align: center;
               font-size: 0.75rem; color: #999; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='header'>
      <h1>Recuperatus PACT</h1>
      <p>Your Promise journey</p>
    </div>
    <div class='body'>
      <p>Hi {displayName},</p>
      <div class='milestone'><p>💪 Three weeks strong — day 21 of 90</p></div>
      <p>Research suggests it takes somewhere between 21 and 66 days to form a new habit — and you've just crossed the first milestone. What once required willpower is starting to feel automatic.</p>
      <p>The next stretch is about reinforcing what's working. If something isn't, now is a great time to adjust before bad patterns cement themselves.</p>
      <a href='{dashboardUrl}' class='btn'>Check my progress</a>
      <p style='font-size:0.85rem; color:#666;'>
        Keep going — 69 days remaining on your Promise.
      </p>
    </div>
    <div class='footer'>
      <p>Recuperatus PACT — Don't wait for a diagnosis to start living well.</p>
      <p>recuperatus.com</p>
    </div>
  </div>
</body>
</html>";

            return await SendEmailAsync(toEmail,
                "Three weeks strong — you're building something real", html);
        }

        // -- Day 30 : reflection ---------------------------------------------

        private async Task<bool> SendDay30EmailAsync(
            string toEmail, string displayName, string dashboardUrl)
        {
            var html = $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'/>
  <style>
    body {{ font-family: 'Segoe UI', sans-serif; background: #f4f4f8; margin: 0; padding: 2rem; }}
    .card {{ background: white; border-radius: 12px; max-width: 480px; margin: 0 auto; overflow: hidden; }}
    .header {{ background: #3333CC; padding: 2rem; text-align: center; }}
    .header h1 {{ color: #E8C84A; font-size: 1.4rem; margin: 0; }}
    .header p  {{ color: rgba(255,255,255,0.75); margin: 0.4rem 0 0; font-size: 0.9rem; }}
    .body {{ padding: 2rem; }}
    .body p {{ color: #333; line-height: 1.6; margin-bottom: 1rem; }}
    .milestone {{ background: #f0f0ff; border-left: 4px solid #E8C84A; border-radius: 0 8px 8px 0;
                  padding: 1rem 1.25rem; margin: 1.5rem 0; }}
    .milestone p {{ margin: 0; color: #3333CC; font-weight: 600; font-size: 1rem; }}
    .questions {{ background: #fafafa; border: 1px solid #e8e8f0; border-radius: 8px;
                  padding: 1rem 1.25rem; margin: 1.5rem 0; }}
    .questions p {{ margin: 0 0 0.5rem; color: #444; font-size: 0.9rem; }}
    .questions p:last-child {{ margin: 0; }}
    .btn {{ display: inline-block; background: #3333CC; color: white; text-decoration: none;
            padding: 0.75rem 2rem; border-radius: 8px; font-size: 1rem; margin: 1rem 0; }}
    .footer {{ padding: 1rem 2rem; background: #f7f7ff; text-align: center;
               font-size: 0.75rem; color: #999; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='header'>
      <h1>Recuperatus PACT</h1>
      <p>Your Promise journey</p>
    </div>
    <div class='body'>
      <p>Hi {displayName},</p>
      <div class='milestone'><p>📅 One month in — day 30 of 90</p></div>
      <p>A full month. That deserves a proper reflection, not just a pat on the back.</p>
      <p>Take a few minutes to ask yourself:</p>
      <div class='questions'>
        <p>→ What has actually changed in the last 30 days?</p>
        <p>→ Which habits are holding? Which ones are slipping?</p>
        <p>→ What would the next 30 days look like if you stayed consistent?</p>
      </div>
      <p>You've got 60 days left on your Promise. That's enough time to make the second month even better than the first.</p>
      <a href='{dashboardUrl}' class='btn'>Review my reports</a>
    </div>
    <div class='footer'>
      <p>Recuperatus PACT — Don't wait for a diagnosis to start living well.</p>
      <p>recuperatus.com</p>
    </div>
  </div>
</body>
</html>";

            return await SendEmailAsync(toEmail,
                "One month in — time to reflect", html);
        }

        // -- Day 60 : motivation for the home stretch ------------------------

        private async Task<bool> SendDay60EmailAsync(
            string toEmail, string displayName, string dashboardUrl)
        {
            var html = $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'/>
  <style>
    body {{ font-family: 'Segoe UI', sans-serif; background: #f4f4f8; margin: 0; padding: 2rem; }}
    .card {{ background: white; border-radius: 12px; max-width: 480px; margin: 0 auto; overflow: hidden; }}
    .header {{ background: #3333CC; padding: 2rem; text-align: center; }}
    .header h1 {{ color: #E8C84A; font-size: 1.4rem; margin: 0; }}
    .header p  {{ color: rgba(255,255,255,0.75); margin: 0.4rem 0 0; font-size: 0.9rem; }}
    .body {{ padding: 2rem; }}
    .body p {{ color: #333; line-height: 1.6; margin-bottom: 1rem; }}
    .milestone {{ background: #f0f0ff; border-left: 4px solid #E8C84A; border-radius: 0 8px 8px 0;
                  padding: 1rem 1.25rem; margin: 1.5rem 0; }}
    .milestone p {{ margin: 0; color: #3333CC; font-weight: 600; font-size: 1rem; }}
    .stat-row {{ display: flex; gap: 1rem; margin: 1.5rem 0; }}
    .stat {{ flex: 1; text-align: center; background: #f7f7ff; border-radius: 8px; padding: 1rem; }}
    .stat .num {{ font-size: 1.8rem; font-weight: 700; color: #3333CC; line-height: 1; }}
    .stat .lbl {{ font-size: 0.75rem; color: #888; margin-top: 0.25rem; }}
    .btn {{ display: inline-block; background: #3333CC; color: white; text-decoration: none;
            padding: 0.75rem 2rem; border-radius: 8px; font-size: 1rem; margin: 1rem 0; }}
    .footer {{ padding: 1rem 2rem; background: #f7f7ff; text-align: center;
               font-size: 0.75rem; color: #999; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='header'>
      <h1>Recuperatus PACT</h1>
      <p>Your Promise journey</p>
    </div>
    <div class='body'>
      <p>Hi {displayName},</p>
      <div class='milestone'><p>🏁 The home stretch — day 60 of 90</p></div>
      <div class='stat-row'>
        <div class='stat'><div class='num'>60</div><div class='lbl'>days done</div></div>
        <div class='stat'><div class='num'>30</div><div class='lbl'>days to go</div></div>
      </div>
      <p>Two thirds of the way. Most people who make it to day 60 finish — so the numbers are in your favour.</p>
      <p>The last 30 days are where the real consolidation happens. The habits you've been building become your baseline, not your effort. Finish strong.</p>
      <a href='{dashboardUrl}' class='btn'>See where I stand</a>
      <p style='font-size:0.85rem; color:#666;'>
        30 days remaining on your Promise.
      </p>
    </div>
    <div class='footer'>
      <p>Recuperatus PACT — Don't wait for a diagnosis to start living well.</p>
      <p>recuperatus.com</p>
    </div>
  </div>
</body>
</html>";

            return await SendEmailAsync(toEmail,
                "60 days in — the home stretch begins", html);
        }

        // -- Day 89 : heads-up, choice, renewal ------------------------------

        private async Task<bool> SendDay89EmailAsync(
            string toEmail, string displayName, string dashboardUrl)
        {
            var pricingUrl = dashboardUrl.Replace("/dashboard", "/pricing");

            var html = $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'/>
  <style>
    body {{ font-family: 'Segoe UI', sans-serif; background: #f4f4f8; margin: 0; padding: 2rem; }}
    .card {{ background: white; border-radius: 12px; max-width: 480px; margin: 0 auto; overflow: hidden; }}
    .header {{ background: #3333CC; padding: 2rem; text-align: center; }}
    .header h1 {{ color: #E8C84A; font-size: 1.4rem; margin: 0; }}
    .header p  {{ color: rgba(255,255,255,0.75); margin: 0.4rem 0 0; font-size: 0.9rem; }}
    .body {{ padding: 2rem; }}
    .body p {{ color: #333; line-height: 1.6; margin-bottom: 1rem; }}
    .milestone {{ background: #fff3cd; border-left: 4px solid #E8C84A; border-radius: 0 8px 8px 0;
                  padding: 1rem 1.25rem; margin: 1.5rem 0; }}
    .milestone p {{ margin: 0; color: #856404; font-weight: 600; font-size: 1rem; }}
    .option-box {{ border: 1px solid #e0e0f0; border-radius: 8px; padding: 1rem 1.25rem;
                   margin: 1rem 0; }}
    .option-box h3 {{ color: #3333CC; font-size: 0.95rem; margin: 0 0 0.4rem; }}
    .option-box p {{ margin: 0; color: #555; font-size: 0.85rem; }}
    .btn {{ display: inline-block; background: #3333CC; color: white; text-decoration: none;
            padding: 0.75rem 2rem; border-radius: 8px; font-size: 1rem; margin: 1rem 0; }}
    .btn-secondary {{ display: inline-block; background: transparent; color: #3333CC;
                      border: 2px solid #3333CC; text-decoration: none;
                      padding: 0.65rem 1.5rem; border-radius: 8px; font-size: 0.9rem; margin: 0.5rem 0; }}
    .footer {{ padding: 1rem 2rem; background: #f7f7ff; text-align: center;
               font-size: 0.75rem; color: #999; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='header'>
      <h1>Recuperatus PACT</h1>
      <p>Your Promise journey</p>
    </div>
    <div class='body'>
      <p>Hi {displayName},</p>
      <div class='milestone'><p>⏳ Your Promise expires tomorrow — day 89 of 90</p></div>
      <p>You did it. 90 days ago you made a Promise and you kept it. That's not nothing — that's everything.</p>
      <p>Tomorrow your Promise plan expires and your account returns to the free tier. Here's what that means for you:</p>
      <div class='option-box'>
        <h3>Stay on Free</h3>
        <p>You keep your existing PACTs and all your history. You're limited to 2 active PACTs. No action needed — this happens automatically.</p>
      </div>
      <div class='option-box'>
        <h3>Upgrade to Paid</h3>
        <p>Unlimited PACTs, full reports, accountability partners, and reminders. Keep building without limits.</p>
      </div>
      <p>Whatever you decide, the habits you've built over the last 90 days are yours to keep.</p>
      <a href='{dashboardUrl}' class='btn'>Go to my dashboard</a><br/>
      <a href='{pricingUrl}' class='btn-secondary'>View plan options</a>
    </div>
    <div class='footer'>
      <p>Recuperatus PACT — Don't wait for a diagnosis to start living well.</p>
      <p>recuperatus.com</p>
    </div>
  </div>
</body>
</html>";

            return await SendEmailAsync(toEmail,
                "Your Promise expires tomorrow — what happens next", html);
        }

        // -----------------------------------------------------------------------
        // Reminder emails
        // -----------------------------------------------------------------------

        /// <summary>
        /// Sends a PACT reminder to a user. The copy adapts slightly for
        /// the one_hour_before frequency ("the day is almost over") versus
        /// scheduled reminders ("time to log your session").
        /// </summary>
        public async Task<bool> SendReminderEmailAsync(
            string toEmail,
            string displayName,
            string pactTitle,
            string frequencyId,
            string dashboardUrl)
        {
            var isLastChance = frequencyId == "one_hour_before";

            var subjectLine = isLastChance
                ? $"Still time to log — {pactTitle}"
                : $"Time to log your PACT — {pactTitle}";

            var headline = isLastChance
                ? "The day is almost over"
                : "Ready to log?";

            var bodyText = isLastChance
                ? "The day's winding down, but there's still time to tick off your PACT. A few seconds now keeps your streak intact."
                : "This is your reminder to log today's session. Small, consistent actions are what make a PACT stick — this is one of them.";

            var ctaText = isLastChance
                ? "Log before midnight"
                : "Log today's session";

            var html = $@"
<!DOCTYPE html>
<html>
<head>
  <meta charset='UTF-8'/>
  <style>
    body {{ font-family: 'Segoe UI', sans-serif; background: #f4f4f8; margin: 0; padding: 2rem; }}
    .card {{ background: white; border-radius: 12px; max-width: 480px; margin: 0 auto; overflow: hidden; }}
    .header {{ background: #3333CC; padding: 2rem; text-align: center; }}
    .header h1 {{ color: #E8C84A; font-size: 1.4rem; margin: 0 0 0.25rem; }}
    .header p  {{ color: rgba(255,255,255,0.7); font-size: 0.85rem; margin: 0; }}
    .body {{ padding: 2rem; }}
    .body p {{ color: #333; line-height: 1.6; margin-bottom: 1rem; }}
    .pact-box {{ background: #f7f7ff; border: 1px solid #e0e0f0; border-radius: 8px;
                 padding: 1rem 1.25rem; margin: 1.5rem 0; }}
    .pact-box p  {{ margin: 0 0 0.2rem; color: #888; font-size: 0.75rem;
                    text-transform: uppercase; letter-spacing: 0.06em; }}
    .pact-box strong {{ color: #3333CC; font-size: 1rem; }}
    .btn {{ display: inline-block; background: #3333CC; color: white; text-decoration: none;
            padding: 0.75rem 2rem; border-radius: 8px; font-size: 1rem; margin: 0.5rem 0; }}
    .footer {{ padding: 1rem 2rem; background: #f7f7ff; text-align: center;
               font-size: 0.75rem; color: #999; }}
    .footer a {{ color: #999; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='header'>
      <h1>Recuperatus PACT</h1>
      <p>{headline}</p>
    </div>
    <div class='body'>
      <p>Hi {displayName},</p>
      <div class='pact-box'>
        <p>Your PACT</p>
        <strong>{pactTitle}</strong>
      </div>
      <p>{bodyText}</p>
      <a href='{dashboardUrl}' class='btn'>{ctaText} →</a>
      <p style='font-size:0.8rem; color:#aaa; margin-top:1.5rem;'>
        You set up this reminder on your PACT detail page. You can turn it off there any time.
      </p>
    </div>
    <div class='footer'>
      <p>Recuperatus PACT — Don't wait for a diagnosis to start living well.</p>
      <p><a href='{dashboardUrl}'>recuperatus.com</a></p>
    </div>
  </div>
</body>
</html>";

            return await SendEmailAsync(toEmail, subjectLine, html);
        }

        // -----------------------------------------------------------------------

        private async Task<bool> SendEmailAsync(string toEmail, string subject, string html)
        {
            try
            {
                var body = System.Text.Json.JsonSerializer.Serialize(new
                {
                    from = $"{_settings.FromName} <{_settings.FromEmail}>",
                    to = new[] { toEmail },
                    subject = subject,
                    html = html
                });

                var content = new StringContent(
                    body, System.Text.Encoding.UTF8, "application/json");

                var response = await _http.PostAsync(
                    "https://api.resend.com/emails", content);

                return response.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }
    }
}