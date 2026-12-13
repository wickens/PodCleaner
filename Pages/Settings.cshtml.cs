using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PodcastStudio.Services;

namespace PodcastStudio.Pages;

public class SettingsModel(WebDavSettingsStore store) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string? Password { get; set; }
    [BindProperty] public string FeedWebDavUrl { get; set; } = "";
    [BindProperty] public string PublicFeedUrl { get; set; } = "";
    [BindProperty] public string? MediaWebDavUrl { get; set; }
    [BindProperty] public string? PublicMediaUrl { get; set; }
    public bool HasPassword { get; set; }
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync()
    {
        var settings = await store.LoadAsync();
        Username = settings.Username;
        FeedWebDavUrl = settings.FeedWebDavUrl;
        PublicFeedUrl = settings.PublicFeedUrl;
        MediaWebDavUrl = settings.MediaWebDavUrl;
        PublicMediaUrl = settings.PublicMediaUrl;
        HasPassword = !string.IsNullOrEmpty(settings.Password);
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var existing = await store.LoadAsync();
        HasPassword = !string.IsNullOrEmpty(existing.Password);
        Username = Username?.Trim() ?? "";
        FeedWebDavUrl = FeedWebDavUrl?.Trim() ?? "";
        PublicFeedUrl = PublicFeedUrl?.Trim() ?? "";
        MediaWebDavUrl = MediaWebDavUrl?.Trim() ?? "";
        PublicMediaUrl = PublicMediaUrl?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(Username)) ModelState.AddModelError(nameof(Username), "Enter your Fastmail username.");
        if (TryNormalizeWebDavFolder(FeedWebDavUrl, out var feedFolder)) FeedWebDavUrl = feedFolder;
        else ModelState.AddModelError(nameof(FeedWebDavUrl), "Enter a Fastmail folder path or a full HTTPS WebDAV folder URL.");
        if (!ValidUrl(PublicFeedUrl)) ModelState.AddModelError(nameof(PublicFeedUrl), "Enter the HTTPS public feed folder URL.");
        if (!string.IsNullOrWhiteSpace(MediaWebDavUrl) || !string.IsNullOrWhiteSpace(PublicMediaUrl))
        {
            if (TryNormalizeWebDavFolder(MediaWebDavUrl, out var mediaFolder)) MediaWebDavUrl = mediaFolder;
            else ModelState.AddModelError(nameof(MediaWebDavUrl), "Enter a Fastmail folder path or a full HTTPS WebDAV folder URL.");
            if (!ValidUrl(PublicMediaUrl)) ModelState.AddModelError(nameof(PublicMediaUrl), "Enter the HTTPS public media folder URL.");
        }
        else
        {
            ModelState.Remove(nameof(MediaWebDavUrl));
            ModelState.Remove(nameof(PublicMediaUrl));
        }
        ModelState.Remove(nameof(Password));
        if (string.IsNullOrEmpty(Password) && !HasPassword) ModelState.AddModelError(nameof(Password), "Enter a Fastmail app password.");
        if (!ModelState.IsValid) { Password = ""; return Page(); }
        await store.SaveAsync(new WebDavSettings
        {
            Username = Username,
            Password = string.IsNullOrEmpty(Password) ? existing.Password : Password,
            FeedWebDavUrl = FeedWebDavUrl,
            PublicFeedUrl = PublicFeedUrl,
            MediaWebDavUrl = MediaWebDavUrl,
            PublicMediaUrl = PublicMediaUrl
        });
        Message = "Publishing settings saved. Select Process now on a show to publish its feed.";
        return RedirectToPage();
    }

    private static bool ValidUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo) &&
        string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);

    private static bool TryNormalizeWebDavFolder(string value, out string normalized)
    {
        normalized = "";
        if (ValidUrl(value)) { normalized = value; return true; }
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("//", StringComparison.Ordinal) ||
            value.Contains(':') || value.Contains('\\') || value.Contains('?') || value.Contains('#')) return false;
        var segments = value.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return false;
        try
        {
            var decoded = segments.Select(Uri.UnescapeDataString).ToArray();
            if (decoded.Any(part => part is "." or ".." || part.Contains('/') || part.Contains('\\'))) return false;
            normalized = "https://webdav.fastmail.com/" + string.Join('/', decoded.Select(Uri.EscapeDataString)) + "/";
            return true;
        }
        catch (UriFormatException) { return false; }
    }
}
