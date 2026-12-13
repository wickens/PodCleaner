using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using PodcastStudio.Services;

namespace PodcastStudio.Pages;

public class DeleteShowModel(ShowStore store, ActivityLog activity) : PageModel
{
    public Show Show { get; private set; } = null!;
    public string Title => string.IsNullOrWhiteSpace(Show.Name) ? "this show" : Show.Name;

    public async Task<IActionResult> OnGetAsync(string id)
    {
        var show = (await store.ListAsync()).Find(show => show.Id == id);
        if (show is null) return NotFound();
        Show = show;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string id)
    {
        var show = (await store.ListAsync()).Find(show => show.Id == id);
        if (show is null) return NotFound();
        Show = show;

        var result = await store.DeleteAsync(id);
        if (result == DeleteShowResult.NotFound) return NotFound();
        if (result == DeleteShowResult.Busy)
        {
            ModelState.AddModelError(string.Empty, "Perfect Pod is processing a show. Wait for that run to finish, then try deleting again.");
            return Page();
        }

        var notice = result == DeleteShowResult.DeletedWithFilesRemaining
            ? "Show deleted. Some local files could not be removed. Check the container logs."
            : "Show deleted.";
        await activity.AddAsync(new ActivityEntry(DateTimeOffset.UtcNow, Title, "Deleted", notice));
        TempData["Notice"] = notice;
        return RedirectToPage("/Index");
    }
}
