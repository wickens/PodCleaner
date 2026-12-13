using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;

namespace PodcastStudio.Services;

public sealed class Show
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Token { get; set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    public string Name { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public int MinimumMinutes { get; set; }
    public string ExcludedTitles { get; set; } = "";
    public string ArtworkUrl { get; set; } = "";
    public bool ChapterCleaningEnabled { get; set; }
    public string ChapterKeywords { get; set; } = "sponsor";
    public string ChapterMatchMode { get; set; } = "contains";
    public int EpisodesToProcess { get; set; } = 3;
    public double ChapterEndPaddingSeconds { get; set; }
    public DateTimeOffset? LastSuccess { get; set; }
    public string? LastError { get; set; }
    public string? PublishedFeedUrl { get; set; }
    public bool NeedsProcessing { get; set; }
    public int SettingsRevision { get; set; }
}

public enum DeleteShowResult { Deleted, DeletedWithFilesRemaining, NotFound, Busy }

public sealed class ShowStore
{
    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger<ShowStore> _logger;
    public ShowStore(IConfiguration config, ILogger<ShowStore> logger)
    {
        _directory = config["PODCAST_DATA"] ?? Path.Combine(AppContext.BaseDirectory, "data");
        _logger = logger;
        Directory.CreateDirectory(_directory);
    }
    private string Database => Path.Combine(_directory, "shows.json");
    public string Snapshot(string id) => Path.Combine(_directory, $"{id}.xml");
    public FileStream? TryAcquireRunLock()
    {
        try { return new FileStream(Path.Combine(_directory, "refresh.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }
    public async Task<List<Show>> ListAsync()
    {
        await _gate.WaitAsync();
        try { return await ReadAsync(); }
        finally { _gate.Release(); }
    }
    private async Task<List<Show>> ReadAsync()
    {
        if (!File.Exists(Database)) return [];
        await using var stream = File.OpenRead(Database);
        return await JsonSerializer.DeserializeAsync<List<Show>>(stream) ?? [];
    }
    private async Task WriteAsync(List<Show> shows)
    {
        var temp = Database + ".tmp";
        await using (var stream = File.Create(temp)) await JsonSerializer.SerializeAsync(stream, shows);
        File.Move(temp, Database, true);
    }

    public async Task<DeleteShowResult> DeleteAsync(string id)
    {
        using var runLock = TryAcquireRunLock();
        if (runLock is null) return DeleteShowResult.Busy;

        await _gate.WaitAsync();
        try
        {
            var shows = await ReadAsync();
            if (shows.RemoveAll(show => show.Id == id) == 0) return DeleteShowResult.NotFound;
            await WriteAsync(shows);

            var cache = Path.Combine(_directory, "processed", id);
            bool Clean(Action action)
            {
                try { action(); return true; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("Could not clean up files for deleted show {ShowId}: {ErrorType}, code 0x{Code:X8}", id, ex.GetType().Name, ex.HResult);
                    return false;
                }
            }
            var snapshotDeleted = Clean(() => File.Delete(Snapshot(id)));
            var stagingDeleted = Clean(() => File.Delete(Snapshot(id) + ".tmp"));
            var cacheDeleted = Clean(() =>
            {
                try { Directory.Delete(cache, recursive: true); }
                catch (DirectoryNotFoundException) { }
            });
            return snapshotDeleted && stagingDeleted && cacheDeleted ? DeleteShowResult.Deleted : DeleteShowResult.DeletedWithFilesRemaining;
        }
        finally { _gate.Release(); }
    }
    public async Task SaveAsync(Show show)
    {
        await _gate.WaitAsync();
        try
        {
            var shows = await ReadAsync();
            var index = shows.FindIndex(s => s.Id == show.Id);
            if (index < 0) shows.Add(show); else shows[index] = show;
            await WriteAsync(shows);
        }
        finally { _gate.Release(); }
    }
    public async Task SaveStatusAsync(Show show)
    {
        await _gate.WaitAsync();
        try
        {
            var shows = await ReadAsync();
            var current = shows.Find(s => s.Id == show.Id);
            if (current is null) return;
            current.LastSuccess = show.LastSuccess;
            current.LastError = show.LastError;
            current.PublishedFeedUrl = show.PublishedFeedUrl;
            if (current.SettingsRevision == show.SettingsRevision) current.NeedsProcessing = show.NeedsProcessing;
            if (string.IsNullOrWhiteSpace(current.Name)) current.Name = show.Name;
            var temp = Database + ".tmp";
            await using (var stream = File.Create(temp)) await JsonSerializer.SerializeAsync(stream, shows);
            File.Move(temp, Database, true);
        }
        finally { _gate.Release(); }
    }
    public async Task<bool> MarkNeedsProcessingAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            var shows = await ReadAsync();
            var show = shows.Find(item => item.Id == id);
            if (show is null) return false;
            show.NeedsProcessing = true;
            var temp = Database + ".tmp";
            await using (var stream = File.Create(temp)) await JsonSerializer.SerializeAsync(stream, shows);
            File.Move(temp, Database, true);
            return true;
        }
        finally { _gate.Release(); }
    }
    public async Task<bool> UpdateSettingsAsync(string id, Action<Show> update)
    {
        await _gate.WaitAsync();
        try
        {
            var shows = await ReadAsync();
            var show = shows.Find(item => item.Id == id);
            if (show is null) return false;
            update(show);
            show.SettingsRevision++;
            show.NeedsProcessing = true;
            var temp = Database + ".tmp";
            await using (var stream = File.Create(temp)) await JsonSerializer.SerializeAsync(stream, shows);
            File.Move(temp, Database, true);
            return true;
        }
        finally { _gate.Release(); }
    }
}

public sealed class FeedUpdater(ShowStore store, IHttpClientFactory clients, ChapterProcessor chapterProcessor, FeedPublisher publisher, ProcessingProgress progress, ActivityLog activity, ILogger<FeedUpdater> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    public async Task RefreshAsync(Show show, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var runLock = store.TryAcquireRunLock();
            if (runLock is null)
            {
                logger.LogInformation("The refresh lock is busy. Skipping refresh for show {ShowId}.", show.Id);
                return;
            }
            var current = (await store.ListAsync()).FirstOrDefault(item => item.Id == show.Id);
            if (current is not null) await RefreshLockedAsync(current, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private async Task RefreshLockedAsync(Show show, CancellationToken cancellationToken)
    {
        try
        {
            progress.Begin(show.Id);
            logger.LogInformation("Starting feed refresh for show {ShowId}", show.Id);
            await activity.AddAsync(new ActivityEntry(DateTimeOffset.UtcNow, show.Name, "Started", "Feed refresh started"));
            progress.Report(show.Id, "Fetching the podcast feed");
            var source = new Uri(show.SourceUrl);
            using var response = await clients.CreateClient("feed").GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > 10_000_000) throw new InvalidDataException("Feed exceeds 10 MB.");
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            var finalUri = response.RequestMessage?.RequestUri ?? source;
            var rules = show.ExcludedTitles.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var artwork = Uri.TryCreate(show.ArtworkUrl, UriKind.Absolute, out var uri) ? uri : null;
            progress.Report(show.Id, "Downloading the podcast feed");
            await using var feedBuffer = await ReadFeedAsync(input, cancellationToken);
            progress.Report(show.Id, "Filtering episodes");
            var result = FeedTransformer.Transform(feedBuffer, finalUri, new FeedFilter(show.MinimumMinutes * 60, rules, artwork));
            var channel = result.Document.Root?.Element("channel") ?? throw new InvalidDataException("RSS channel missing.");
            if (string.IsNullOrWhiteSpace(show.Name)) show.Name = ((string?)channel.Element("title"))?.Trim() ?? "Untitled show";
            channel.SetElementValue("title", show.Name);
            channel.SetElementValue(System.Xml.Linq.XName.Get("block", "http://www.itunes.com/dtds/podcast-1.0.dtd"), "yes");
            var rssArtworkTitle = channel.Element("image")?.Element("title");
            if (rssArtworkTitle is not null) rssArtworkTitle.Value = show.Name;
            if (show.ChapterCleaningEnabled)
                await chapterProcessor.ProcessAsync(show, result.Document, cancellationToken);
            var path = store.Snapshot(show.Id);
            var temp = path + ".tmp";
            using (var writer = XmlWriter.Create(temp, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), Indent = true })) result.Document.Save(writer);
            progress.Report(show.Id, "Publishing the feed");
            var publishedUrl = await publisher.PublishAsync(show, temp, cancellationToken);
            File.Move(temp, path, true);
            show.PublishedFeedUrl = publishedUrl;
            show.LastSuccess = DateTimeOffset.UtcNow;
            show.LastError = null;
            show.NeedsProcessing = false;
            logger.LogInformation("Feed refresh completed for show {ShowId}", show.Id);
            await activity.AddAsync(new ActivityEntry(DateTimeOffset.UtcNow, show.Name, "Completed", show.PublishedFeedUrl is null ? "Feed updated locally" : "Feed published"));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var stage = progress.Get(show.Id)?.Stage ?? "processing";
            logger.LogWarning("Feed refresh timed out for show {ShowId} during {Stage}.", show.Id, stage);
            show.LastError = $"Timed out while {stage.ToLowerInvariant()}. Try Process now again.";
            await activity.AddAsync(new ActivityEntry(DateTimeOffset.UtcNow, show.Name, "Failed", show.LastError));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var stage = progress.Get(show.Id)?.Stage ?? "Starting";
            show.LastError = ex is ChapterProcessingException or FeedPublishingException or TimeoutException ? ex.Message : $"{stage} failed ({ex.GetType().Name}, code 0x{ex.HResult:X8}). Check container logs.";
            logger.LogWarning("Feed refresh failed for show {ShowId} during {Stage}: {ErrorType}; {Detail}", show.Id, stage, ex.GetType().Name, show.LastError);
            await activity.AddAsync(new ActivityEntry(DateTimeOffset.UtcNow, show.Name, "Failed", show.LastError));
        }
        finally
        {
            try { await store.SaveStatusAsync(show); }
            finally { progress.End(show.Id); }
        }
    }

    private static async Task<MemoryStream> ReadFeedAsync(Stream input, CancellationToken cancellationToken)
    {
        var output = new MemoryStream();
        try
        {
            var buffer = new byte[81920];
            while (true)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                int read;
                try { read = await input.ReadAsync(buffer, timeout.Token); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                { throw new TimeoutException("The podcast feed stopped sending data for 60 seconds. Try Process now again."); }
                if (read == 0) break;
                if (output.Length + read > 10_000_000) throw new InvalidDataException("RSS exceeds the size limit.");
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            output.Position = 0;
            return output;
        }
        catch { await output.DisposeAsync(); throw; }
    }
}

public sealed class RefreshWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<RefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalMinutes = int.TryParse(configuration["PODCAST_REFRESH_INTERVAL_MINUTES"], out var configured)
            && configured is >= 5 and <= 10080 ? configured : 60;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<ShowStore>();
                var updater = scope.ServiceProvider.GetRequiredService<FeedUpdater>();
                var activity = scope.ServiceProvider.GetRequiredService<ActivityLog>();
                var shows = await store.ListAsync();
                var due = shows.Where(show => show.NeedsProcessing || show.LastSuccess is null || show.LastSuccess < DateTimeOffset.UtcNow.AddMinutes(-intervalMinutes)).ToList();
                var detail = $"Schedule checked: {shows.Count} show(s), {due.Count} due for refresh. Shows not due were not fetched.";
                await activity.AddAsync(new ActivityEntry(DateTimeOffset.UtcNow, "Scheduler", "Checked", detail));
                logger.LogInformation("{Detail}", detail);
                foreach (var show in due) await updater.RefreshAsync(show, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError("Scheduled check failed: {ErrorType}, code 0x{Code:X8}", ex.GetType().Name, ex.HResult);
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ActivityLog>().AddAsync(new ActivityEntry(DateTimeOffset.UtcNow, "Scheduler", "Failed", $"Scheduled check failed ({ex.GetType().Name}, code 0x{ex.HResult:X8})."));
            }
            try { await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
