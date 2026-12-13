using Microsoft.AspNetCore.Mvc.RazorPages;
using PodcastStudio.Services;
namespace PodcastStudio.Pages;
public class ActivityModel(ActivityLog log) : PageModel
{
    public IReadOnlyList<ActivityEntry> Entries { get; set; } = [];
    public async Task OnGetAsync() => Entries = await log.ReadAsync();
}
