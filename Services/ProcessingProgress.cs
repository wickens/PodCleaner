using System.Collections.Concurrent;

namespace PodcastStudio.Services;

public sealed record ProgressSnapshot(string Stage, string? Episode, int? EpisodeNumber, int? EpisodeTotal,
    double? Percent, double? EncodingSecondsRemaining, DateTimeOffset StartedAt, DateTimeOffset UpdatedAt);

public sealed class ProcessingProgress(ILogger<ProcessingProgress> logger)
{
    private readonly ConcurrentDictionary<string, ProgressSnapshot> _active = new();

    public void Begin(string showId) => _active[showId] = new("Starting", null, null, null, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    public ProgressSnapshot? Get(string showId) => _active.GetValueOrDefault(showId);
    public void End(string showId) => _active.TryRemove(showId, out _);

    public void Report(string showId, string stage, string? episode = null, int? number = null, int? total = null, double? percent = null, double? encodingSecondsRemaining = null)
    {
        if (!_active.TryGetValue(showId, out var previous)) return;
        if (previous.Stage != stage || previous.EpisodeNumber != number)
            logger.LogInformation("Show {ShowId}: {Stage} (episode {EpisodeNumber} of {EpisodeTotal})", showId, stage, number, total);
        var now = DateTimeOffset.UtcNow;
        var bounded = percent.HasValue && double.IsFinite(percent.Value) ? Math.Clamp(percent.Value, 0, 100) : (double?)null;
        var remaining = encodingSecondsRemaining is >= 0 and <= 86400 && double.IsFinite(encodingSecondsRemaining.Value) ? encodingSecondsRemaining : null;
        _active[showId] = new ProgressSnapshot(stage, episode, number, total, bounded, remaining, previous.StartedAt, now);
    }
}
