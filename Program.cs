using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using PodcastStudio.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var dataDirectory = builder.Configuration["PODCAST_DATA"] ?? Path.Combine(AppContext.BaseDirectory, "data");
Directory.CreateDirectory(dataDirectory);
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));
builder.Services.AddRazorPages(options => { options.Conventions.AuthorizeFolder("/"); options.Conventions.AllowAnonymousToPage("/Login"); });
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options => { options.LoginPath = "/Login"; options.Cookie.HttpOnly = true; options.Cookie.SameSite = SameSiteMode.Strict; });
builder.Services.AddAuthorization();
builder.Services.AddSingleton<ShowStore>();
builder.Services.AddSingleton<ProcessingProgress>();
builder.Services.AddSingleton<ActivityLog>();
builder.Services.AddHostedService<ActivityRetentionWorker>();
builder.Services.AddSingleton<WebDavSettingsStore>();
builder.Services.AddSingleton<FeedUpdater>();
builder.Services.AddSingleton<ChapterProcessor>();
builder.Services.AddSingleton<FeedPublisher>();
builder.Services.AddSingleton<ApplePodcastLookup>();
builder.Services.AddSingleton<ManualProcessQueue>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<ManualProcessQueue>());
builder.Services.AddHostedService<RefreshWorker>();
builder.Services.AddHttpClient("feed", client => { client.Timeout = TimeSpan.FromSeconds(30); client.DefaultRequestHeaders.UserAgent.ParseAdd("PodcastStudio/1.0"); });
builder.Services.AddHttpClient("media", client => { client.Timeout = TimeSpan.FromMinutes(30); client.DefaultRequestHeaders.UserAgent.ParseAdd("PodcastStudio/1.0"); });
builder.Services.AddHttpClient("apple", client => { client.Timeout = TimeSpan.FromSeconds(15); client.DefaultRequestHeaders.UserAgent.ParseAdd("PodcastStudio/1.0"); });
var app = builder.Build();
app.UseExceptionHandler("/Error");
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
async Task<IResult> GetFeed(string token, ShowStore store)
{
    if (token.Length != 64 || !token.All(Uri.IsHexDigit)) return Results.NotFound();
    var show = (await store.ListAsync()).FirstOrDefault(s => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(s.Token), Encoding.UTF8.GetBytes(token)));
    if (show is null || !File.Exists(store.Snapshot(show.Id))) return Results.NotFound();
    return Results.File(store.Snapshot(show.Id), "application/rss+xml; charset=utf-8");
}
app.MapGet("/feed/private/{token}", GetFeed).AllowAnonymous();
app.MapGet("/feed/{token}", GetFeed).AllowAnonymous();
app.MapGet("/api/shows/{id}/progress", async (string id, HttpContext context, ShowStore store, ProcessingProgress progress, ManualProcessQueue queue) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var show = (await store.ListAsync()).FirstOrDefault(item => item.Id == id);
    if (show is null) return Results.NotFound();
    return Results.Ok(new { active = progress.Get(id), queued = queue.IsPending(id), show.NeedsProcessing, show.LastSuccess, show.LastError });
}).RequireAuthorization();
app.MapRazorPages();
app.Run();
