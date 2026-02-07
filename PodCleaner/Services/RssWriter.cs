using System.Xml;
using System.Xml.Linq;
using PodCleaner.Models;

namespace PodCleaner.Services;

public sealed class RssWriter
{
    private static readonly XNamespace ItunesNs = "http://www.itunes.com/dtds/podcast-1.0.dtd";

    public async Task WriteAsync(
        PodcastFeed feed,
        string outputFeedPath,
        string mediaBaseUrl,
        IReadOnlyDictionary<string, EpisodeStateRecord> episodeState)
    {
        var normalizedMediaBaseUrl = mediaBaseUrl.TrimEnd('/');
        var channel = new XElement("channel",
            new XElement("title", $"🧹 {feed.Title}"),
            new XElement("link", feed.Link),
            new XElement("description", feed.Description),
            new XElement("language", feed.Language),
            new XElement("lastBuildDate", DateTimeOffset.UtcNow.ToString("r")));

        if (!string.IsNullOrWhiteSpace(feed.ShowArtworkUrl))
        {
            channel.Add(new XElement("image",
                new XElement("url", feed.ShowArtworkUrl),
                new XElement("title", $"🧹 {feed.Title}"),
                new XElement("link", feed.Link)));
            channel.Add(new XElement(ItunesNs + "image", new XAttribute("href", feed.ShowArtworkUrl)));
        }

        foreach (var episode in feed.Episodes.OrderByDescending(e => e.PublishDateUtc))
        {
            if (!episodeState.TryGetValue(episode.Id, out var cleaned))
            {
                continue;
            }

            var enclosureUrl = $"{normalizedMediaBaseUrl}/{cleaned.OutputFileName}";
            var item = new XElement("item",
                new XElement("title", $"🧹 {episode.Title}"),
                new XElement("link", episode.Link),
                new XElement("description", new XCData(episode.Description)),
                new XElement("guid", episode.Id),
                new XElement("pubDate", episode.PublishDateUtc.ToString("r")),
                new XElement("enclosure",
                    new XAttribute("url", enclosureUrl),
                    new XAttribute("type", cleaned.EnclosureContentType),
                    new XAttribute("length", cleaned.OutputFileSize.ToString())));

            if (!string.IsNullOrWhiteSpace(episode.ArtworkUrl))
            {
                item.Add(new XElement(ItunesNs + "image", new XAttribute("href", episode.ArtworkUrl)));
            }

            channel.Add(item);
        }

        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("rss",
                new XAttribute("version", "2.0"),
                new XAttribute(XNamespace.Xmlns + "itunes", ItunesNs.NamespaceName),
                channel));

        Directory.CreateDirectory(Path.GetDirectoryName(outputFeedPath)!);
        var settings = new XmlWriterSettings
        {
            Async = true,
            Indent = true,
            Encoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };

        await using var stream = File.Create(outputFeedPath);
        await using var writer = XmlWriter.Create(stream, settings);
        document.WriteTo(writer);
        await writer.FlushAsync();
    }
}
