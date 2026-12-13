using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PodcastStudio.Services;
namespace PodcastStudio.Pages;
public class IndexModel(ShowStore store, ManualProcessQueue queue, ApplePodcastLookup appleLookup) : PageModel
{
    public List<Show> Shows { get; set; } = [];
    [BindProperty, StringLength(100)] public string? Name { get; set; }
    [BindProperty, Required, Url] public string SourceUrl { get; set; } = "";
    [BindProperty, Range(0, 10000)] public int MinimumMinutes { get; set; }
    [BindProperty] public string? ExcludedTitles { get; set; }
    [BindProperty] public string? ArtworkUrl { get; set; }
    [BindProperty] public bool ChapterCleaningEnabled { get; set; }
    [BindProperty] public string? ChapterKeywords { get; set; }
    [BindProperty] public string ChapterMatchMode { get; set; } = "contains";
    [BindProperty, Range(1, 100)] public int EpisodesToProcess { get; set; } = 3;
    [BindProperty, Range(0, 30)] public double ChapterEndPaddingSeconds { get; set; }
    public string? LookupMessage { get; set; }
    public async Task OnGetAsync() => Shows = await store.ListAsync();
    public async Task<IActionResult> OnPostLookupAsync()
    {
        ModelState.Clear();
        if (await ResolveAppleUrlAsync()) LookupMessage = "RSS feed found. Check the details below and add your show.";
        Shows = await store.ListAsync();
        return Page();
    }
    public async Task<IActionResult> OnPostAddAsync()
    {
        if (!Uri.TryCreate(SourceUrl, UriKind.Absolute, out var source) || source.Scheme is not ("https" or "http")) ModelState.AddModelError(nameof(SourceUrl), "Enter an HTTP or HTTPS feed URL.");
        else if (ApplePodcastLookup.IsAppleUrl(source) && !await ResolveAppleUrlAsync()) { Shows = await store.ListAsync(); return Page(); }
        if (!string.IsNullOrEmpty(ArtworkUrl) && (!Uri.TryCreate(ArtworkUrl, UriKind.Absolute, out var image) || image.Scheme is not ("https" or "http"))) ModelState.AddModelError(nameof(ArtworkUrl), "Enter an HTTP or HTTPS image URL.");
        if (ChapterMatchMode is not ("contains" or "starts-with")) ModelState.AddModelError(nameof(ChapterMatchMode), "Choose a valid chapter matching mode.");
        if (!ModelState.IsValid) { Shows = await store.ListAsync(); return Page(); }
        if (ChapterCleaningEnabled && string.IsNullOrWhiteSpace(ChapterKeywords)) { ModelState.AddModelError(nameof(ChapterKeywords), "Add at least one chapter title filter."); Shows = await store.ListAsync(); return Page(); }
        var show = new Show { Name = Name?.Trim() ?? "", SourceUrl = SourceUrl, MinimumMinutes = MinimumMinutes, ExcludedTitles = ExcludedTitles ?? "", ArtworkUrl = ArtworkUrl ?? "", ChapterCleaningEnabled = ChapterCleaningEnabled, ChapterKeywords = ChapterKeywords ?? "sponsor", ChapterMatchMode = ChapterMatchMode, EpisodesToProcess = EpisodesToProcess, ChapterEndPaddingSeconds = ChapterEndPaddingSeconds, NeedsProcessing = true };
        await store.SaveAsync(show);
        queue.Enqueue(show.Id);
        return RedirectToPage();
    }
    private async Task<bool> ResolveAppleUrlAsync()
    {
        if (!Uri.TryCreate(SourceUrl, UriKind.Absolute, out var uri) || !ApplePodcastLookup.IsAppleUrl(uri))
        {
            ModelState.AddModelError(nameof(SourceUrl), "Paste an Apple Podcasts show URL to look up its RSS feed.");
            return false;
        }
        try
        {
            var podcast = await appleLookup.ResolveAsync(uri, HttpContext.RequestAborted);
            SourceUrl = podcast.FeedUrl;
            ModelState.Remove(nameof(SourceUrl));
            if (string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(podcast.Name))
            {
                Name = podcast.Name;
                ModelState.Remove(nameof(Name));
            }
            return true;
        }
        catch (InvalidOperationException ex) { ModelState.AddModelError(nameof(SourceUrl), ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            ModelState.AddModelError(nameof(SourceUrl), "Couldn’t contact Apple Podcasts. Try again or paste the RSS URL instead.");
        }
        return false;
    }
    public async Task<IActionResult> OnPostProcessNowAsync(string id)
    {
        if (!await store.MarkNeedsProcessingAsync(id)) return NotFound();
        queue.Enqueue(id);
        return RedirectToPage();
    }
    public async Task<IActionResult> OnPostUpdateAsync(string id, string? showTitle, int? existingMinimumMinutes, string? existingExcludedTitles, bool chapterEnabled, string? chapterKeywords, string? chapterMatchMode, int? existingEpisodesToProcess, double? chapterPadding)
    {
        var show = (await store.ListAsync()).FirstOrDefault(s => s.Id == id);
        if (show is null) return NotFound();
        if (string.IsNullOrWhiteSpace(showTitle) || showTitle.Length > 100 || existingMinimumMinutes is null or < 0 or > 10000 || existingEpisodesToProcess is null or < 1 or > 100 || chapterMatchMode is not ("contains" or "starts-with") || chapterPadding is null || !double.IsFinite(chapterPadding.Value) || chapterPadding < 0 || chapterPadding > 30 || (chapterEnabled && string.IsNullOrWhiteSpace(chapterKeywords)))
        {
            ModelState.Clear();
            ModelState.AddModelError(string.Empty, "Check the show title, duration, chapter filters, episode count, and padding.");
            Shows = await store.ListAsync();
            return Page();
        }
        var saved = await store.UpdateSettingsAsync(id, current =>
        {
            current.Name = showTitle.Trim();
            current.MinimumMinutes = existingMinimumMinutes.Value;
            current.ExcludedTitles = existingExcludedTitles ?? "";
            current.ChapterCleaningEnabled = chapterEnabled;
            current.ChapterKeywords = chapterKeywords ?? "";
            current.ChapterMatchMode = chapterMatchMode;
            current.EpisodesToProcess = existingEpisodesToProcess.Value;
            current.ChapterEndPaddingSeconds = chapterPadding.Value;
        });
        if (!saved) return NotFound();
        queue.Enqueue(id);
        return RedirectToPage();
    }
}
