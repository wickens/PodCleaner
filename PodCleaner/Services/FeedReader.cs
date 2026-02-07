using System.Xml.Linq;
using PodCleaner.Models;

namespace PodCleaner.Services;

public sealed class FeedReader
{
    private static readonly HttpClient Http = new();
    private static readonly XNamespace ItunesNs = "http://www.itunes.com/dtds/podcast-1.0.dtd";
    private static readonly XNamespace MediaNs = "http://search.yahoo.com/mrss/";
    private readonly RetryOptions _retryOptions;

    public FeedReader(RetryOptions retryOptions)
    {
        _retryOptions = retryOptions;
    }

    public async Task<PodcastFeed> ReadAsync(string feedUrl)
    {
        await using var stream = await RetryHelper.ExecuteAsync(
            async () => await Http.GetStreamAsync(feedUrl),
            _retryOptions,
            $"download feed: {feedUrl}");
        var document = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        var channel = document.Root?.Element("channel")
            ?? throw new InvalidOperationException("RSS channel element not found.");

        var feed = new PodcastFeed
        {
            Title = channel.Element("title")?.Value?.Trim() ?? string.Empty,
            Link = channel.Element("link")?.Value?.Trim() ?? string.Empty,
            Description = channel.Element("description")?.Value?.Trim() ?? string.Empty,
            Language = channel.Element("language")?.Value?.Trim() ?? string.Empty,
            ShowArtworkUrl = ResolveShowArtworkUrl(channel)
        };

        foreach (var item in channel.Elements("item"))
        {
            var enclosure = item.Element("enclosure");
            var enclosureUrl = enclosure?.Attribute("url")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(enclosureUrl))
            {
                continue;
            }

            var id = item.Element("guid")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(id))
            {
                id = enclosureUrl;
            }

            var pubDateRaw = item.Element("pubDate")?.Value?.Trim();
            var pubDate = DateTimeOffset.TryParse(pubDateRaw, out var parsedDate)
                ? parsedDate.ToUniversalTime()
                : DateTimeOffset.UnixEpoch;

            long? enclosureLength = null;
            if (long.TryParse(enclosure?.Attribute("length")?.Value?.Trim(), out var parsedLength))
            {
                enclosureLength = parsedLength;
            }

            feed.Episodes.Add(new PodcastEpisode
            {
                Id = id!,
                Title = item.Element("title")?.Value?.Trim() ?? "Untitled Episode",
                Link = item.Element("link")?.Value?.Trim() ?? string.Empty,
                Description = item.Element("description")?.Value?.Trim() ?? string.Empty,
                PublishDateUtc = pubDate,
                EnclosureUrl = enclosureUrl,
                EnclosureType = enclosure?.Attribute("type")?.Value?.Trim() ?? "audio/mpeg",
                EnclosureLength = enclosureLength,
                ArtworkUrl = ResolveEpisodeArtworkUrl(item)
            });
        }

        return feed;
    }

    private static string? ResolveShowArtworkUrl(XElement channel)
    {
        var rssImageUrl = channel.Element("image")?.Element("url")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(rssImageUrl))
        {
            return rssImageUrl;
        }

        var itunesImage = channel.Element(ItunesNs + "image")?.Attribute("href")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(itunesImage))
        {
            return itunesImage;
        }

        var mediaThumbnail = channel.Element(MediaNs + "thumbnail")?.Attribute("url")?.Value?.Trim();
        return string.IsNullOrWhiteSpace(mediaThumbnail) ? null : mediaThumbnail;
    }

    private static string? ResolveEpisodeArtworkUrl(XElement item)
    {
        var itunesImage = item.Element(ItunesNs + "image")?.Attribute("href")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(itunesImage))
        {
            return itunesImage;
        }

        var mediaThumbnail = item.Element(MediaNs + "thumbnail")?.Attribute("url")?.Value?.Trim();
        return string.IsNullOrWhiteSpace(mediaThumbnail) ? null : mediaThumbnail;
    }

}
