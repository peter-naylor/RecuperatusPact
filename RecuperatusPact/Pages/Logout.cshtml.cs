using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace RecuperatusPact.Pages
{
    public class LogoutModel : PageModel
    {
        private readonly Supabase.Client _supabase;

        public LogoutModel(Supabase.Client supabase)
        {
            _supabase = supabase;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            await _supabase.Auth.SignOut();
            HttpContext.Session.Clear();
            return RedirectToPage("/Login");
        }
    }
}