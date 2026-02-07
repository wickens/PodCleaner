namespace PodCleaner.Models;

public sealed class PodcastFeed
{
    public string Title { get; set; } = string.Empty;
    public string Link { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string? ShowArtworkUrl { get; set; }
    public List<PodcastEpisode> Episodes { get; set; } = new();
}

public sealed class PodcastEpisode
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Link { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTimeOffset PublishDateUtc { get; set; }
    public string EnclosureUrl { get; set; } = string.Empty;
    public string EnclosureType { get; set; } = "audio/mpeg";
    public long? EnclosureLength { get; set; }
    public string? ArtworkUrl { get; set; }
}

public sealed class ProcessedState
{
    public Dictionary<string, PodcastState> Podcasts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class PodcastState
{
    public Dictionary<string, EpisodeStateRecord> Episodes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class EpisodeStateRecord
{
    public string EpisodeId { get; set; } = string.Empty;
    public string OutputFileName { get; set; } = string.Empty;
    public long OutputFileSize { get; set; }
    public string EnclosureContentType { get; set; } = "audio/mpeg";
    public DateTimeOffset ProcessedAtUtc { get; set; }
}
