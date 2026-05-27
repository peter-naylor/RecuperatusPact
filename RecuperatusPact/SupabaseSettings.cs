using Microsoft.AspNetCore.Builder;

namespace RecuperatusPact
{
    public class SupabaseSettings
    {
        public string Url { get; set; } = "";
        public string AnonKey { get; set; } = "";

        /// <summary>
        /// Supabase service role key — bypasses RLS. Used only by the Stripe
        /// webhook handler to write paid subscription rows (migration 006
        /// deliberately blocks anon-key inserts for plan_id = 'paid').
        /// Get it from: Supabase dashboard → Settings → API → service_role key.
        /// Never expose this in client-side code.
        /// </summary>
        public string ServiceKey { get; set; } = "";
    }
}
