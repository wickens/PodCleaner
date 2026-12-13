using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PodcastStudio.Services;

public sealed record ApplePodcast(string FeedUrl, string? Name);

public sealed class ApplePodcastLookup(IHttpClientFactory clients)
{
    public static bool IsAppleUrl(Uri uri) =>
        uri.Host.Equals("podcasts.apple.com", StringComparison.OrdinalIgnoreCase) ||
        uri.Host.Equals("itunes.apple.com", StringComparison.OrdinalIgnoreCase);

    public async Task<ApplePodcast> ResolveAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        if (uri.Scheme is not ("http" or "https") || !IsAppleUrl(uri))
            throw new InvalidOperationException("Enter a valid Apple Podcasts show URL.");

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var idSegment = segments.FirstOrDefault(segment => Regex.IsMatch(segment, @"^id[0-9]+$", RegexOptions.IgnoreCase));
        if (idSegment is null || !segments.Contains("podcast", StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("This Apple Podcasts link does not contain a show ID. Try the show’s Apple Podcasts URL or its RSS URL.");

        var country = segments.Length > 0 && Regex.IsMatch(segments[0], @"^[a-z]{2}$", RegexOptions.IgnoreCase)
            ? segments[0].ToLowerInvariant() : "us";
        var id = idSegment[2..];
        using var response = await clients.CreateClient("apple").GetAsync(
            $"https://itunes.apple.com/lookup?id={id}&entity=podcast&country={country}", cancellationToken);
        response.EnsureSuccessStatusCode();
        using var result = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("Apple returned an empty response. Try the RSS URL instead.");
        if (result.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in results.EnumerateArray())
            {
                if (!item.TryGetProperty("kind", out var kind) || kind.GetString() != "podcast" ||
                    !item.TryGetProperty("feedUrl", out var feed) || feed.ValueKind != JsonValueKind.String)
                    continue;
                var feedUrl = feed.GetString();
                if (Uri.TryCreate(feedUrl, UriKind.Absolute, out var parsed) && parsed.Scheme is "http" or "https")
                {
                    var name = item.TryGetProperty("collectionName", out var collection) && collection.ValueKind == JsonValueKind.String
                        ? collection.GetString() : null;
                    return new ApplePodcast(parsed.AbsoluteUri, name);
                }
            }
        }
        throw new InvalidOperationException("Apple did not return an RSS feed for this show. Try pasting its RSS URL instead.");
    }
}
