using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace PodcastStudio.Services;

public sealed class ChapterProcessingException(string message) : Exception(message);

public sealed class ChapterProcessor(IConfiguration configuration, IHttpClientFactory clients, WebDavSettingsStore settingsStore, ProcessingProgress progress, ILogger<ChapterProcessor> logger)
{
    private static readonly XNamespace Itunes = "http://www.itunes.com/dtds/podcast-1.0.dtd";
    private static readonly XNamespace Podcast = "https://podcastindex.org/namespace/1.0";
    private readonly string _data = configuration["PODCAST_DATA"] ?? Path.Combine(AppContext.BaseDirectory, "data");
    private sealed record Processed(string? Url, long Length, string? ContentType, double Duration);

    public async Task ProcessAsync(Show show, XDocument document, CancellationToken cancellationToken)
    {
        var keywords = show.ChapterKeywords.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (keywords.Length == 0) throw new ChapterProcessingException("Add at least one chapter title filter.");
        var settings = await settingsStore.LoadAsync();
        var baseUrl = settings.MediaWebDavUrl;
        var username = settings.Username;
        var password = settings.Password;
        var publicBaseUrl = settings.PublicMediaUrl;
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var destination) || destination.Scheme != "https" ||
            !Uri.TryCreate(publicBaseUrl, UriKind.Absolute, out var publicBase) || publicBase.Scheme != "https" ||
            string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            throw new ChapterProcessingException("Set the Fastmail WebDAV URL, username, app password, and public media URL before enabling chapter removal.");

        var channel = document.Root?.Element("channel") ?? throw new InvalidDataException("RSS channel missing.");
        var items = channel.Elements("item").ToList();
        var processItems = items.OrderByDescending(item =>
                DateTimeOffset.TryParse((string?)item.Element("pubDate"), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var date) ? date : DateTimeOffset.MinValue)
            .Take(show.EpisodesToProcess).ToList();
        var cacheDirectory = Path.Combine(_data, "processed", show.Id);
        Directory.CreateDirectory(cacheDirectory);
        foreach (var item in processItems.Concat(items.Where(item => !processItems.Contains(item))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var enclosure = item.Element("enclosure");
            if (!Uri.TryCreate((string?)enclosure?.Attribute("url"), UriKind.Absolute, out var source) || source.Scheme is not ("http" or "https")) continue;
            var identity = (string?)item.Element("guid") ?? source.AbsoluteUri;
            var keyData = show.ChapterMatchMode == "starts-with"
                ? JsonSerializer.Serialize(new { version = 3, identity, url = source.AbsoluteUri, keywords, show.ChapterMatchMode, show.ChapterEndPaddingSeconds, destination = destination.AbsoluteUri, publicBase = publicBase.AbsoluteUri })
                : JsonSerializer.Serialize(new { version = 2, identity, url = source.AbsoluteUri, keywords, show.ChapterEndPaddingSeconds, destination = destination.AbsoluteUri, publicBase = publicBase.AbsoluteUri });
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyData))).ToLowerInvariant();
            var statePath = Path.Combine(cacheDirectory, key + ".json");
            Processed? processed = null;
            if (File.Exists(statePath))
            {
                await using var state = File.OpenRead(statePath);
                processed = await JsonSerializer.DeserializeAsync<Processed>(state, cancellationToken: cancellationToken);
            }
            if (processed is null)
            {
                if (!processItems.Contains(item)) continue;
                var episodeTitle = ((string?)item.Element("title"))?.Trim() ?? "Untitled episode";
                var episodeNumber = processItems.IndexOf(item) + 1;
                void Report(string stage, double? percent, double? remaining) => progress.Report(show.Id, stage, episodeTitle, episodeNumber, processItems.Count, percent, remaining);
                try
                {
                    processed = await ProcessEpisodeAsync(source, destination, publicBase, username, password, show.Token, key, keywords, show.ChapterMatchMode, show.ChapterEndPaddingSeconds, Report, cancellationToken);
                }
                catch (HttpRequestException ex)
                {
                    var stage = progress.Get(show.Id)?.Stage ?? "Processing episode audio";
                    var status = ex.StatusCode is null ? "" : $" (HTTP {(int)ex.StatusCode.Value})";
                    var reason = ex.InnerException is IOException io ? $" {FileFailure(io)}" : $" Network error: {ex.HttpRequestError}.";
                    throw new ChapterProcessingException($"{stage} failed{status}.{reason}");
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    throw new ChapterProcessingException("FFmpeg or ffprobe is missing. Install both to remove chapters.");
                }
                catch (AudioProcessException ex)
                {
                    var stage = progress.Get(show.Id)?.Stage ?? "Processing episode audio";
                    throw new ChapterProcessingException($"{stage} failed: {ex.Message}");
                }
                catch (InvalidOperationException)
                {
                    var stage = progress.Get(show.Id)?.Stage ?? "Processing episode audio";
                    throw new ChapterProcessingException($"{stage} failed: audio processing produced an invalid result.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    var stage = progress.Get(show.Id)?.Stage ?? "Preparing episode audio";
                    throw new ChapterProcessingException($"{stage} failed: {FileFailure(ex)}");
                }
                var temp = statePath + ".tmp";
                await using (var state = File.Create(temp)) await JsonSerializer.SerializeAsync(state, processed, cancellationToken: cancellationToken);
                File.Move(temp, statePath, true);
            }
            if (processed.Url is null) continue;
            enclosure!.SetAttributeValue("url", processed.Url);
            enclosure.SetAttributeValue("length", processed.Length);
            enclosure.SetAttributeValue("type", processed.ContentType);
            item.Elements(Itunes + "duration").Remove();
            item.Add(new XElement(Itunes + "duration", Math.Ceiling(processed.Duration).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            item.Elements(Podcast + "chapters").Remove();
            item.Elements(Podcast + "transcript").Remove();
        }
    }

    private async Task<Processed> ProcessEpisodeAsync(Uri source, Uri destination, Uri publicBase, string username, string password, string showToken, string key, string[] keywords, string matchMode, double padding, Action<string, double?, double?> report, CancellationToken cancellationToken)
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "podcast-studio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            var extension = Path.GetExtension(source.AbsolutePath).ToLowerInvariant();
            if (extension is not (".mp3" or ".m4a" or ".m4b" or ".mp4")) extension = ".mp3";
            var input = Path.Combine(tempDirectory, "source" + extension);
            var output = Path.Combine(tempDirectory, "cleaned" + extension);
            report("Connecting to the episode host", null, null);
            using var response = await clients.CreateClient("media").GetAsync(source, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > 1_000_000_000) throw new ChapterProcessingException("Episode exceeds the 1 GB download limit.");
            await using (var inputStream = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var outputStream = File.Create(input))
            {
                var buffer = new byte[81920];
                long total = 0;
                var contentLength = response.Content.Headers.ContentLength;
                report("Downloading audio", contentLength > 0 ? 0 : null, null);
                while (true)
                {
                    int read;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(60));
                    try { read = await inputStream.ReadAsync(buffer, timeout.Token); }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    { throw new ChapterProcessingException("The episode download stopped receiving data for 60 seconds. Try Process now again."); }
                    if (read == 0) break;
                    total += read;
                    if (total > 1_000_000_000) throw new ChapterProcessingException("Episode exceeds the 1 GB download limit.");
                    await outputStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    report("Downloading audio", contentLength > 0 ? total * 100d / contentLength.Value : null, null);
                }
            }
            if (!await new AudioCleaner(logger).RemoveSponsorChaptersAsync(input, output, keywords, padding, cancellationToken, matchMode, report)) return new Processed(null, 0, null, 0);
            var filename = $"private-{showToken}-{key}{extension}";
            var remote = new Uri(destination.AbsoluteUri.TrimEnd('/') + "/" + filename);
            var publicUrl = new Uri(publicBase.AbsoluteUri.TrimEnd('/') + "/" + filename);
            var contentType = extension == ".mp3" ? "audio/mpeg" : "audio/mp4";
            using var request = new HttpRequestMessage(HttpMethod.Put, remote);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password)));
            await using var media = File.OpenRead(output);
            request.Content = new StreamContent(media);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            request.Content.Headers.ContentLength = media.Length;
            report("Uploading cleaned audio to Fastmail", null, null);
            using var upload = await clients.CreateClient("media").SendAsync(request, cancellationToken);
            upload.EnsureSuccessStatusCode();
            report("Checking the uploaded audio", null, null);
            using var verify = new HttpRequestMessage(HttpMethod.Head, publicUrl);
            using var verified = await clients.CreateClient("media").SendAsync(verify, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            verified.EnsureSuccessStatusCode();
            if (verified.Content.Headers.ContentLength is long remoteLength && remoteLength != media.Length) throw new ChapterProcessingException("Uploaded media size does not match the public file.");
            var duration = await ReadDurationAsync(output, cancellationToken);
            return new Processed(publicUrl.AbsoluteUri, media.Length, contentType, duration);
        }
        finally
        {
            try { Directory.Delete(tempDirectory, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { logger.LogWarning("Could not remove temporary episode files: {Detail}", FileFailure(ex)); }
        }
    }

    private static string FileFailure(Exception ex)
    {
        var message = ex.Message;
        var reason = ex is UnauthorizedAccessException || message.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ? "Permission denied." :
            message.Contains("No space left on device", StringComparison.OrdinalIgnoreCase) ? "Storage is full." :
            message.Contains("Input/output error", StringComparison.OrdinalIgnoreCase) ? "Storage input/output error; check the NAS share and connection." :
            message.Contains("No such file or directory", StringComparison.OrdinalIgnoreCase) ? "A required file or folder was not found." :
            message.Contains("Connection reset", StringComparison.OrdinalIgnoreCase) ? "The connection was reset." :
            "A file or network I/O operation failed; check the NAS share, permissions and available space.";
        return $"{reason} {ex.GetType().Name}, code 0x{ex.HResult:X8}.";
    }

    private static async Task<double> ReadDurationAsync(string file, CancellationToken cancellationToken)
    {
        var process = new System.Diagnostics.Process { StartInfo = new System.Diagnostics.ProcessStartInfo("ffprobe") { RedirectStandardOutput = true, RedirectStandardError = true } };
        foreach (var arg in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "default=noprint_wrappers=1:nokey=1", file }) process.StartInfo.ArgumentList.Add(arg);
        using (process)
        {
            process.Start();
            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0 || !double.TryParse(output, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var duration)) throw new InvalidOperationException("Could not inspect cleaned audio: " + error);
            return duration;
        }
    }
}
