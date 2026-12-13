using System.Collections.Concurrent;
using System.Threading.Channels;

namespace PodcastStudio.Services;

public sealed class ManualProcessQueue(ShowStore store, FeedUpdater updater, ILogger<ManualProcessQueue> logger) : BackgroundService
{
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, byte> _pending = new();

    public bool IsPending(string showId) => _pending.ContainsKey(showId);

    public void Enqueue(string showId)
    {
        if (_pending.TryAdd(showId, 0) && !_queue.Writer.TryWrite(showId))
            _pending.TryRemove(showId, out _);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            int? revision = null;
            try
            {
                var show = (await store.ListAsync()).FirstOrDefault(item => item.Id == id);
                if (show is not null)
                {
                    revision = show.SettingsRevision;
                    await updater.RefreshAsync(show, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Manual processing failed for show {ShowId}.", id); }
            finally
            {
                _pending.TryRemove(id, out _);
                if (!stoppingToken.IsCancellationRequested && revision.HasValue)
                {
                    var current = (await store.ListAsync()).FirstOrDefault(item => item.Id == id);
                    if (current is not null && current.NeedsProcessing && current.SettingsRevision != revision.Value) Enqueue(id);
                }
            }
        }
    }
}
