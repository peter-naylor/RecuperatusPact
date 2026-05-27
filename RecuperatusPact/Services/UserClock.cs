namespace RecuperatusPact.Services
{
    /// <summary>
    /// Per-user timezone helper. Replaces the hardcoded NzTimeZone /
    /// NzToday pattern that was duplicated across Dashboard, Reports,
    /// CreatePact and TakePromise.
    ///
    /// Takes an IANA timezone string ("Pacific/Auckland", "Europe/London",
    /// "America/New_York"...) which is what browsers return via
    /// Intl.DateTimeFormat().resolvedOptions().timeZone. .NET 8's ICU
    /// support accepts these natively on Windows and Linux.
    ///
    /// Static helper rather than a DI service because it holds no state
    /// and is called from many places — keeps the call sites short.
    /// </summary>
    public static class UserClock
    {
        /// <summary>
        /// The current local date in the given user's timezone.
        /// </summary>
        public static DateTime TodayIn(string? ianaTimezone)
        {
            var tz = Resolve(ianaTimezone);
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz).Date;
        }

        /// <summary>
        /// Convert a UTC timestamp to a date in the user's local timezone.
        /// Used for things like rendering completed_at on a PACT card.
        /// </summary>
        public static DateTime LocalDateOf(DateTime utcStamp, string? ianaTimezone)
        {
            var tz = Resolve(ianaTimezone);
            return TimeZoneInfo.ConvertTimeFromUtc(
                utcStamp.ToUniversalTime(), tz).Date;
        }

        /// <summary>
        /// The user's timezone as a TimeZoneInfo, falling back to UTC for
        /// any unrecognised or missing identifier. Public so callers that
        /// need the TimeZoneInfo directly (e.g. for formatting) can grab it.
        /// </summary>
        public static TimeZoneInfo Resolve(string? iana)
        {
            if (string.IsNullOrWhiteSpace(iana)) return TimeZoneInfo.Utc;
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(iana);
            }
            catch
            {
                // Unknown timezone — better to display UTC than crash.
                return TimeZoneInfo.Utc;
            }
        }

        /// <summary>
        /// Convenience: read the user's timezone from HttpContext.Session
        /// with a UTC fallback. Centralised so the session key isn't
        /// scattered as a magic string.
        /// </summary>
        public static string FromSession(Microsoft.AspNetCore.Http.HttpContext? context)
        {
            return context?.Session?.GetString("timezone") ?? "UTC";
        }
    }
}
