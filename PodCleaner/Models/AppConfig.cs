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
    public WhisperCppConfig? WhisperCpp { get; set; }
    public OpenAiConfig? OpenAi { get; set; }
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
    public List<AdKeywordRuleConfig>? AdKeywordRules { get; set; }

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

    public IReadOnlyList<AdKeywordRuleConfig> GetAdKeywordRules()
    {
        if (AdKeywordRules is null || AdKeywordRules.Count == 0)
        {
            return Array.Empty<AdKeywordRuleConfig>();
        }

        return AdKeywordRules
            .Where(static r => !string.IsNullOrWhiteSpace(r.StartPhrase) && !string.IsNullOrWhiteSpace(r.EndPhrase))
            .Select(static r => new AdKeywordRuleConfig
            {
                Name = string.IsNullOrWhiteSpace(r.Name) ? "Ad segment" : r.Name.Trim(),
                StartPhrase = r.StartPhrase.Trim(),
                EndPhrase = r.EndPhrase.Trim(),
                Notes = r.Notes?.Trim()
            })
            .ToList();
    }
}

public sealed class AdKeywordRuleConfig
{
    public string? Name { get; set; }
    public string StartPhrase { get; set; } = string.Empty;
    public string EndPhrase { get; set; } = string.Empty;
    public string? Notes { get; set; }
}

public sealed class WhisperCppConfig
{
    public string Command { get; set; } = "whisper-cli";
    public string ModelPath { get; set; } = string.Empty;
    public string Language { get; set; } = "en";
    public int Threads { get; set; } = 4;
    public string? ExtraArgs { get; set; }
}

public sealed class OpenAiConfig
{
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "gpt-4o-mini";
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public int TimeoutSeconds { get; set; } = 120;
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
