using System.Text.Json;

namespace PodcastStudio.Services;

public sealed record ActivityEntry(DateTimeOffset At, string Show, string Outcome, string? Detail);

public sealed class ActivityLog(IConfiguration configuration, ILogger<ActivityLog> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path = Path.Combine(configuration["PODCAST_DATA"] ?? Path.Combine(AppContext.BaseDirectory, "data"), "activity.json");

    public async Task<IReadOnlyList<ActivityEntry>> ReadAsync()
    {
        await _gate.WaitAsync();
        try { var entries = await LoadAsync(); await WriteAsync(entries); return entries.OrderByDescending(x => x.At).ToList(); }
        finally { _gate.Release(); }
    }

    public async Task AddAsync(ActivityEntry entry)
    {
        await _gate.WaitAsync();
        try { var entries = await LoadAsync(); entries.Add(entry); await WriteAsync(entries); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { logger.LogWarning("Could not save activity history: {ErrorType}", ex.GetType().Name); }
        finally { _gate.Release(); }
    }

    private async Task<List<ActivityEntry>> LoadAsync()
    {
        if (!File.Exists(_path)) return [];
        await using var input = File.OpenRead(_path);
        var entries = await JsonSerializer.DeserializeAsync<List<ActivityEntry>>(input) ?? [];
        return entries.Where(x => x.At >= DateTimeOffset.UtcNow.AddDays(-30)).ToList();
    }

    private async Task WriteAsync(List<ActivityEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        await using (var output = File.Create(temp)) await JsonSerializer.SerializeAsync(output, entries);
        File.Move(temp, _path, true);
    }
}

public sealed class ActivityRetentionWorker(ActivityLog log, ILogger<ActivityRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
        do
        {
            try { await log.ReadAsync(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { logger.LogWarning("Could not trim activity history: {ErrorType}", ex.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
