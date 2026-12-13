using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace PodcastStudio.Pages;
public class LoginModel(IConfiguration configuration) : PageModel
{
    [BindProperty] public string Password { get; set; } = "";
    public string? Error { get; set; }
    public async Task<IActionResult> OnPostAsync()
    {
        var expected = configuration["PODCAST_ADMIN_PASSWORD"];
        if (string.IsNullOrEmpty(expected) || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(Password))))
        {
            Error = "Unable to sign in. Check your password and configuration.";
            return Page();
        }
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "Admin")], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(new ClaimsPrincipal(identity));
        return RedirectToPage("/Index");
    }
}
