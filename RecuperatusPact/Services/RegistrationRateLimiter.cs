namespace RecuperatusPact.Services
{
    /// <summary>
    /// In-memory IP-based rate limiter for the registration endpoint.
    ///
    /// Allows up to <see cref="MaxAttempts"/> POST attempts per IP within
    /// a <see cref="WindowDuration"/> sliding window. Once the limit is
    /// exceeded the IP is blocked for <see cref="BlockDuration"/>.
    ///
    /// Registered as a singleton so the counters survive across requests.
    /// State is in-process only — resets on app restart, which is acceptable:
    /// a bot that gets blocked and waits for a restart has still been slowed
    /// significantly, and the honeypot + Turnstile layers catch most attempts
    /// before they ever reach this check.
    ///
    /// Thread-safe via lock on the dictionary.
    /// </summary>
    public class RegistrationRateLimiter
    {
        private const int MaxAttempts    = 5;
        private static readonly TimeSpan WindowDuration = TimeSpan.FromHours(1);
        private static readonly TimeSpan BlockDuration  = TimeSpan.FromHours(1);

        private readonly Dictionary<string, IpRecord> _records = new();
        private readonly object _lock = new();

        /// <summary>
        /// Records an attempt from <paramref name="ip"/> and returns whether
        /// the request should be allowed through.
        /// Returns false if the IP is currently blocked or has just exceeded
        /// the limit (in which case it is now blocked).
        /// </summary>
        public bool TryRecord(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return true; // can't identify — let through

            lock (_lock)
            {
                Purge(); // remove stale entries first

                if (!_records.TryGetValue(ip, out var record))
                {
                    record = new IpRecord();
                    _records[ip] = record;
                }

                // If currently blocked, reject immediately.
                if (record.BlockedUntil.HasValue && record.BlockedUntil.Value > DateTime.UtcNow)
                    return false;

                // Clear an expired block.
                if (record.BlockedUntil.HasValue)
                {
                    record.BlockedUntil = null;
                    record.Attempts.Clear();
                }

                // Evict attempts outside the sliding window.
                var cutoff = DateTime.UtcNow - WindowDuration;
                record.Attempts.RemoveAll(t => t < cutoff);

                record.Attempts.Add(DateTime.UtcNow);

                if (record.Attempts.Count > MaxAttempts)
                {
                    record.BlockedUntil = DateTime.UtcNow + BlockDuration;
                    return false;
                }

                return true;
            }
        }

        /// <summary>
        /// Returns a human-friendly message telling the user how long they
        /// must wait. Call only when <see cref="TryRecord"/> returned false.
        /// </summary>
        public string BlockMessage(string ip)
        {
            lock (_lock)
            {
                if (_records.TryGetValue(ip, out var record)
                    && record.BlockedUntil.HasValue
                    && record.BlockedUntil.Value > DateTime.UtcNow)
                {
                    var remaining = record.BlockedUntil.Value - DateTime.UtcNow;
                    var mins = (int)Math.Ceiling(remaining.TotalMinutes);
                    return mins <= 1
                        ? "Too many sign-up attempts from this connection. Please try again in a minute."
                        : $"Too many sign-up attempts from this connection. Please try again in {mins} minutes.";
                }
                return "Too many sign-up attempts. Please try again later.";
            }
        }

        // Remove IPs with no recent activity and no active block to keep
        // memory bounded. Called inside the lock on every request.
        private void Purge()
        {
            var cutoff = DateTime.UtcNow - WindowDuration;
            var toRemove = _records
                .Where(kv =>
                    (kv.Value.BlockedUntil == null || kv.Value.BlockedUntil < DateTime.UtcNow)
                    && kv.Value.Attempts.All(t => t < cutoff))
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in toRemove)
                _records.Remove(key);
        }

        private class IpRecord
        {
            public List<DateTime> Attempts    { get; } = new();
            public DateTime?      BlockedUntil { get; set; }
        }
    }
}
