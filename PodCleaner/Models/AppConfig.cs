using System.Text.Json;
using System.Text.Json.Serialization;

namespace PodCleaner.Models;

public sealed class AppConfig
{
    public string TempDirectory { get; set; } = "/tmp/podcleaner";
    public string OutputBaseDirectory { get; set; } = "output";
    public string StateFilePath { get; set; } = "state/processed-episodes.json";
    public string LockFilePath { get; set; } = "state/podcleaner.lock";
    public int MediaRetentionDays { get; set; } = 30;
    public int NetworkRetryCount { get; set; } = 3;
    public int NetworkRetryDelaySeconds { get; set; } = 2;
    public string PublicMediaBaseUrl { get; set; } = "https://example.com/podcasts";
    public WebDavConfig? WebDav { get; set; }
    public List<PodcastConfig> Podcasts { get; set; } = new();

    public static async Task<AppConfig> LoadAsync(string configPath)
    {
        if (!File.Exists(configPath))
        {
            throw new FileNotFoundException(
                $"Configuration file was not found at '{configPath}'. Copy appsettings.example.json and customize it.");
        }

        await using var stream = File.OpenRead(configPath);
        var config = await JsonSerializer.DeserializeAsync<AppConfig>(stream, SerializerOptions.Json);
        if (config is null)
        {
            throw new InvalidOperationException("Configuration file could not be parsed.");
        }

        if (config.Podcasts.Count == 0)
        {
            throw new InvalidOperationException("Configuration must include at least one podcast entry.");
        }

        return config;
    }
}

public sealed class PodcastConfig
{
    public string Name { get; set; } = string.Empty;
    public string FeedUrl { get; set; } = string.Empty;
    public string? OutputDirectory { get; set; }
    public string? OutputFeedFileName { get; set; } = "feed.xml";
    public int EpisodesToProcess { get; set; } = 1;
    public List<string>? SponsorChapterPrefixes { get; set; } = new() { "Sponsor" };

    // Backward compatibility with old single-prefix config.
    [JsonPropertyName("sponsorChapterPrefix")]
    public string? SponsorChapterPrefixLegacy { get; set; }

    public IReadOnlyList<string> GetChapterPrefixes()
    {
        if (SponsorChapterPrefixes is not null && SponsorChapterPrefixes.Count > 0)
        {
            return SponsorChapterPrefixes
                .Where(static p => !string.IsNullOrWhiteSpace(p))
                .Select(static p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(SponsorChapterPrefixLegacy))
        {
            return new[] { SponsorChapterPrefixLegacy.Trim() };
        }

        return Array.Empty<string>();
    }
}

public sealed class WebDavConfig
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string RemoteFeedDirectory { get; set; } = string.Empty;
    public string RemoteMediaDirectory { get; set; } = string.Empty;
}

internal static class SerializerOptions
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };
}
