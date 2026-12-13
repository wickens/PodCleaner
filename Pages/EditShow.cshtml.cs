using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PodcastStudio.Services;

namespace PodcastStudio.Pages;

public class EditShowModel(ShowStore store, ManualProcessQueue queue, ApplePodcastLookup appleLookup) : PageModel
{
    [BindProperty] public EditShowInput Input { get; set; } = new();

    public sealed class EditShowInput
    {
        [Required] public string Id { get; set; } = "";
        [Required, StringLength(100)] public string Title { get; set; } = "";
        [Required, Url] public string SourceUrl { get; set; } = "";
        [Range(0, 10000)] public int MinimumMinutes { get; set; }
        public string? ExcludedTitles { get; set; }
        public string? ArtworkUrl { get; set; }
        public bool ChapterEnabled { get; set; }
        public string? ChapterKeywords { get; set; }
        [Required] public string ChapterMatchMode { get; set; } = "contains";
        [Range(1, 100)] public int EpisodesToProcess { get; set; } = 3;
        [Range(0, 30)] public double ChapterPadding { get; set; }
    }

    public async Task<IActionResult> OnGetAsync(string id)
    {
        var show = (await store.ListAsync()).FirstOrDefault(item => item.Id == id);
        if (show is null) return NotFound();
        Input = new EditShowInput
        {
            Id = show.Id, Title = show.Name, SourceUrl = show.SourceUrl, MinimumMinutes = show.MinimumMinutes,
            ExcludedTitles = show.ExcludedTitles, ArtworkUrl = show.ArtworkUrl,
            ChapterEnabled = show.ChapterCleaningEnabled, ChapterKeywords = show.ChapterKeywords,
            ChapterMatchMode = show.ChapterMatchMode, EpisodesToProcess = show.EpisodesToProcess,
            ChapterPadding = show.ChapterEndPaddingSeconds
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var show = (await store.ListAsync()).FirstOrDefault(item => item.Id == Input.Id);
        if (show is null) return NotFound();
        if (!Uri.TryCreate(Input.SourceUrl, UriKind.Absolute, out var source) || source.Scheme is not ("http" or "https"))
            ModelState.AddModelError("Input.SourceUrl", "Enter a valid HTTP or HTTPS feed URL.");
        if (!string.IsNullOrWhiteSpace(Input.ArtworkUrl) && (!Uri.TryCreate(Input.ArtworkUrl, UriKind.Absolute, out var artwork) || artwork.Scheme is not ("http" or "https")))
            ModelState.AddModelError("Input.ArtworkUrl", "Enter a valid HTTP or HTTPS image URL.");
        if (Input.ChapterMatchMode is not ("contains" or "starts-with"))
            ModelState.AddModelError("Input.ChapterMatchMode", "Choose a valid matching mode.");
        if (Input.ChapterEnabled && string.IsNullOrWhiteSpace(Input.ChapterKeywords))
            ModelState.AddModelError("Input.ChapterKeywords", "Add at least one chapter title filter.");
        if (!double.IsFinite(Input.ChapterPadding)) ModelState.AddModelError("Input.ChapterPadding", "Enter a valid number of seconds.");
        if (!ModelState.IsValid) return Page();
        if (source is not null && ApplePodcastLookup.IsAppleUrl(source))
        {
            try { Input.SourceUrl = (await appleLookup.ResolveAsync(source, HttpContext.RequestAborted)).FeedUrl; }
            catch (InvalidOperationException ex) { ModelState.AddModelError("Input.SourceUrl", ex.Message); return Page(); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            { ModelState.AddModelError("Input.SourceUrl", "Couldn’t contact Apple Podcasts. Try again or paste the RSS URL instead."); return Page(); }
        }
        var saved = await store.UpdateSettingsAsync(Input.Id, current =>
        {
            current.Name = Input.Title.Trim();
            current.SourceUrl = Input.SourceUrl.Trim();
            current.MinimumMinutes = Input.MinimumMinutes;
            current.ExcludedTitles = Input.ExcludedTitles ?? "";
            current.ArtworkUrl = Input.ArtworkUrl?.Trim() ?? "";
            current.ChapterCleaningEnabled = Input.ChapterEnabled;
            current.ChapterKeywords = Input.ChapterKeywords ?? "";
            current.ChapterMatchMode = Input.ChapterMatchMode;
            current.EpisodesToProcess = Input.EpisodesToProcess;
            current.ChapterEndPaddingSeconds = Input.ChapterPadding;
        });
        if (!saved) return NotFound();
        queue.Enqueue(Input.Id);
        TempData["Notice"] = "Show settings saved. Processing is queued.";
        return RedirectToPage("/Index");
    }
}
