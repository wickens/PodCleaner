using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace PodcastStudio.Services;

public sealed record FeedFilter(int MinimumDurationSeconds, IReadOnlyList<string> ExcludedTitles, Uri? ArtworkUrl);
public sealed record EpisodeDecision(string Title, string Id, string Reason);
public sealed record FeedResult(XDocument Document, IReadOnlyList<EpisodeDecision> Decisions);

public static class FeedTransformer
{
    private static readonly XNamespace Itunes = "http://www.itunes.com/dtds/podcast-1.0.dtd";
    private static readonly XNamespace Media = "http://search.yahoo.com/mrss/";

    public static FeedResult Transform(Stream source, Uri sourceUri, FeedFilter filter)
    {
        using var reader = XmlReader.Create(source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 10_000_000
        });
        var doc = XDocument.Load(reader);
        var channel = doc.Root?.Element("channel") ?? throw new InvalidDataException("RSS channel missing.");
        var decisions = new List<EpisodeDecision>();
        foreach (var item in channel.Elements("item").ToList())
        {
            var enclosure = item.Element("enclosure");
            var enclosureUrl = (string?)enclosure?.Attribute("url");
            Uri? resolved = null;
            if (!string.IsNullOrWhiteSpace(enclosureUrl) && Uri.TryCreate(sourceUri, enclosureUrl, out resolved))
                enclosure!.SetAttributeValue("url", resolved.AbsoluteUri);

            var id = ((string?)item.Element("guid"))?.Trim();
            if (string.IsNullOrEmpty(id) && resolved is not null)
            {
                id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(resolved!.AbsoluteUri))).ToLowerInvariant();
                item.Add(new XElement("guid", new XAttribute("isPermaLink", "false"), id));
            }
            var title = (string?)item.Element("title") ?? "Untitled episode";
            var duration = ParseDuration((string?)item.Element(Itunes + "duration"));
            var excluded = filter.ExcludedTitles.Any(rule => !string.IsNullOrWhiteSpace(rule) && title.Contains(rule.Trim(), StringComparison.OrdinalIgnoreCase));
            var reason = excluded ? "Title excluded" : duration.HasValue && duration.Value < filter.MinimumDurationSeconds ? "Below minimum duration" : duration.HasValue ? "Included" : "Duration unknown";
            decisions.Add(new EpisodeDecision(title, id ?? "", reason));
            if (reason is "Title excluded" or "Below minimum duration") { item.Remove(); continue; }
            item.Elements(Itunes + "image").Remove();
            item.Elements(Media + "thumbnail").Remove();
            item.Elements(Media + "content").Elements(Media + "thumbnail").Remove();
        }
        if (filter.ArtworkUrl is not null)
        {
            channel.Elements(Itunes + "image").Remove();
            channel.Elements("image").Remove();
            channel.Add(new XElement(Itunes + "image", new XAttribute("href", filter.ArtworkUrl.AbsoluteUri)));
            channel.Add(new XElement("image", new XElement("url", filter.ArtworkUrl.AbsoluteUri),
                new XElement("title", (string?)channel.Element("title") ?? "Podcast"),
                new XElement("link", (string?)channel.Element("link") ?? sourceUri.AbsoluteUri)));
        }
        return new FeedResult(doc, decisions);
    }

    public static int? ParseDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split(':');
        if (parts.Length is < 1 or > 3) return null;
        long seconds = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 0 || (i > 0 && value >= 60)) return null;
            seconds = seconds * 60 + value;
            if (seconds > int.MaxValue) return null;
        }
        return (int)seconds;
    }
}
