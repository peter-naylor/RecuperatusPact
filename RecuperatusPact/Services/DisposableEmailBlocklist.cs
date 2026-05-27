namespace RecuperatusPact.Services
{
    /// <summary>
    /// Checks whether an email address uses a known disposable / throwaway
    /// domain. Blocks the most common services cheaply and without any
    /// external dependency.
    ///
    /// This is not an exhaustive list — determined attackers can always find
    /// an unlisted domain — but it stops the lazy majority and is trivially
    /// maintained by adding entries to the set below.
    ///
    /// Register as a singleton (the set is read-only after construction).
    /// </summary>
    public class DisposableEmailBlocklist
    {
        private static readonly HashSet<string> BlockedDomains = new(
            StringComparer.OrdinalIgnoreCase)
        {
            // ---- High-volume throwaway services ----
            "mailinator.com",
            "guerrillamail.com",
            "guerrillamail.net",
            "guerrillamail.org",
            "guerrillamail.de",
            "guerrillamail.biz",
            "guerrillamail.info",
            "guerrillamailblock.com",
            "grr.la",
            "sharklasers.com",
            "spam4.me",
            "trashmail.com",
            "trashmail.me",
            "trashmail.net",
            "trashmail.io",
            "trashmail.at",
            "trashmail.org",
            "yopmail.com",
            "yopmail.fr",
            "cool.fr.nf",
            "jetable.fr.nf",
            "nospam.ze.tc",
            "nomail.xl.cx",
            "mega.zik.dj",
            "speed.1s.fr",
            "courriel.fr.nf",
            "moncourrier.fr.nf",
            "monemail.fr.nf",
            "monmail.fr.nf",
            "tempmail.com",
            "temp-mail.org",
            "temp-mail.io",
            "tempinbox.com",
            "throwam.com",
            "throwaway.email",
            "dispostable.com",
            "mailnull.com",
            "spamgourmet.com",
            "spamgourmet.net",
            "spamgourmet.org",
            "spamobox.com",
            "spamspot.com",
            "spamthisplease.com",
            "maildrop.cc",
            "getairmail.com",
            "filzmail.com",
            "fakemail.net",
            "fakeinbox.com",
            "discard.email",
            "discardmail.com",
            "discardmail.de",
            "spamfree24.org",
            "spamfree24.de",
            "spamfree24.eu",
            "spamfree24.net",
            "spamfree24.info",
            "spamfree24.com",
            "deadaddress.com",
            "mailexpire.com",
            "spammotel.com",
            "spam.la",
            "binkmail.com",
            "bobmail.info",
            "mailnew.com",
            "tempr.email",
            "crapmail.org",
            "thankyou2010.com",
            "trash-mail.com",
            "trashdevil.com",
            "trashdevil.de",
            "trashemail.de",
            "trashmail.fr",
            "trashmail2.com",
            "wegwerfmail.de",
            "wegwerfmail.net",
            "wegwerfmail.org",
            "kasmail.com",
            "spamfree.eu",
            "anoninbox.net",
            "bspamfree.org",
            "garbagemail.org",
            "junk.burner.ru",
            "mt2015.com",
            "mt2016.com",
            "mt2017.com",
            "nwldx.com",
            "pjjkp.com",
            "r4nd0m.de",
            "rhyta.com",
            "teleworm.com",
            "teleworm.us",
            "tlpn.org",
            "veryrealemail.com",
            "xoxy.net",
        };

        /// <summary>
        /// Returns true if the email's domain is on the blocklist.
        /// </summary>
        public bool IsBlocked(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;

            var atIndex = email.LastIndexOf('@');
            if (atIndex < 0 || atIndex == email.Length - 1) return false;

            var domain = email[(atIndex + 1)..].Trim();
            return BlockedDomains.Contains(domain);
        }
    }
}
