using System.Net.Http.Headers;
using System.Text;

namespace PodcastStudio.Services;

public sealed class FeedPublishingException(string message) : Exception(message);

public sealed class FeedPublisher(WebDavSettingsStore settingsStore, IHttpClientFactory clients, ILogger<FeedPublisher> logger)
{
    public async Task<string?> PublishAsync(Show show, string feedPath, CancellationToken cancellationToken)
    {
        var settings = await settingsStore.LoadAsync();
        if (string.IsNullOrWhiteSpace(settings.FeedWebDavUrl) && string.IsNullOrWhiteSpace(settings.PublicFeedUrl)) return null;
        var username = settings.Username;
        var password = settings.Password;
        if (!TryFolder(settings.FeedWebDavUrl, out var remoteFolder) ||
            !TryFolder(settings.PublicFeedUrl, out var publicFolder) ||
            string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            throw new FeedPublishingException("Set both Fastmail feed URLs and WebDAV credentials before publishing.");

        var filename = $"private-{show.Token}.xml";
        var destination = new Uri(remoteFolder!, filename);
        var staging = new Uri(remoteFolder!, $"private-{show.Token}-{Guid.NewGuid():N}.tmp");
        var publicUrl = new Uri(publicFolder!, filename);
        var client = clients.CreateClient("media");
        var stage = "Uploading the feed to Fastmail";
        try
        {
            using (var upload = new HttpRequestMessage(HttpMethod.Put, staging))
            {
                Authorize(upload, username, password);
                upload.Content = new StreamContent(File.OpenRead(feedPath));
                upload.Content.Headers.ContentType = new MediaTypeHeaderValue("application/rss+xml");
                upload.Content.Headers.ContentLength = new FileInfo(feedPath).Length;
                using var result = await client.SendAsync(upload, cancellationToken);
                result.EnsureSuccessStatusCode();
            }
            stage = "Publishing the uploaded feed";
            using (var move = new HttpRequestMessage(new HttpMethod("MOVE"), staging))
            {
                Authorize(move, username, password);
                move.Headers.TryAddWithoutValidation("Destination", destination.AbsoluteUri);
                move.Headers.TryAddWithoutValidation("Overwrite", "T");
                using var result = await client.SendAsync(move, cancellationToken);
                result.EnsureSuccessStatusCode();
            }
            stage = "Checking the public feed";
            await VerifyPublicFeedAsync(client, publicUrl, feedPath, cancellationToken);
            return publicUrl.AbsoluteUri;
        }
        catch (HttpRequestException ex)
        {
            var status = ex.StatusCode is null ? $"network error {ex.HttpRequestError}" : $"HTTP {(int)ex.StatusCode.Value}";
            var published = stage == "Checking the public feed" ? " The feed was uploaded and may already be available." : "";
            throw new FeedPublishingException($"{stage} failed ({status}).{published} Check the WebDAV and public feed settings.");
        }
        catch (System.Xml.XmlException)
        {
            throw new FeedPublishingException("The public feed URL did not return valid RSS. The feed may already be uploaded; check the Fastmail public URL mapping.");
        }
        finally
        {
            try
            {
                using var cleanup = new HttpRequestMessage(HttpMethod.Delete, staging);
                Authorize(cleanup, username, password);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var ignored = await client.SendAsync(cleanup, timeout.Token);
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) { }
        }
    }

    private async Task VerifyPublicFeedAsync(HttpClient client, Uri publicUrl, string feedPath, CancellationToken cancellationToken)
    {
        var expected = System.Xml.Linq.XDocument.Load(feedPath);
        var delays = new[] { 2, 4, 8, 16 };
        string? lastProblem = null;
        for (var attempt = 0; attempt <= delays.Length; attempt++)
        {
            using (var verify = new HttpRequestMessage(HttpMethod.Get, publicUrl))
            using (var response = await client.SendAsync(verify, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    lastProblem = "The public URL returned HTTP 404";
                else
                {
                    response.EnsureSuccessStatusCode();
                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                    using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 10_000_000, IgnoreWhitespace = true });
                    var actual = System.Xml.Linq.XDocument.Load(reader);
                    if (actual.Root?.Name.LocalName != "rss")
                        throw new FeedPublishingException("The public feed URL did not return RSS. The feed may already be uploaded; check the Fastmail public URL mapping.");
                    if (System.Xml.Linq.XNode.DeepEquals(actual.Root, expected.Root)) return;
                    lastProblem = "The public feed did not match the uploaded feed";
                }
            }
            if (attempt < delays.Length)
            {
                logger.LogInformation("Public feed verification attempt {Attempt} failed: {Problem}. Retrying in {DelaySeconds} seconds.", attempt + 1, lastProblem, delays[attempt]);
                await Task.Delay(TimeSpan.FromSeconds(delays[attempt]), cancellationToken);
            }
        }
        throw new FeedPublishingException($"{lastProblem} after 5 checks over approximately 30 seconds. The feed was uploaded and may become available later; check the public URL and Fastmail folder mapping.");
    }

    private static bool TryFolder(string? value, out Uri? folder)
    {
        folder = null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        return Uri.TryCreate(uri.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute, out folder);
    }

    private static void Authorize(HttpRequestMessage request, string username, string password) =>
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password)));
}
