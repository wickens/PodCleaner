using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace PodCleaner.Services;

public sealed class WebDavUploader
{
    private static readonly HttpClient Http = new();
    private static readonly XNamespace DavNamespace = "DAV:";
    private readonly RetryOptions _retryOptions;

    public WebDavUploader(RetryOptions retryOptions)
    {
        _retryOptions = retryOptions;
    }

    public async Task UploadFileAsync(
        string baseUrl,
        string username,
        string password,
        string remoteFilePath,
        string localFilePath,
        string contentType)
    {
        var directoryPath = GetDirectoryPath(remoteFilePath);
        if (!string.IsNullOrWhiteSpace(directoryPath))
        {
            await EnsureDirectoryAsync(baseUrl, username, password, directoryPath);
        }

        var requestUri = BuildUri(baseUrl, remoteFilePath);
        using var response = await SendWithRetryAsync(() =>
        {
            var fileStream = File.OpenRead(localFilePath);
            var request = new HttpRequestMessage(HttpMethod.Put, requestUri)
            {
                Content = new StreamContent(fileStream)
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            request.Content.Headers.ContentLength = fileStream.Length;
            ApplyBasicAuth(request, username, password);
            return Task.FromResult(request);
        }, $"WebDAV upload: {requestUri}");

        if (!response.IsSuccessStatusCode)
        {
            var details = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"WebDAV upload failed ({(int)response.StatusCode} {response.ReasonPhrase}) for {requestUri}. {details}");
        }
    }

    public async Task DeleteFilesOlderThanAsync(
        string baseUrl,
        string username,
        string password,
        string remoteDirectoryPath,
        DateTimeOffset cutoffUtc)
    {
        var directoryUri = BuildUri(baseUrl, remoteDirectoryPath);
        var xml = await RunPropfindAsync(directoryUri, username, password);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return;
        }

        var document = XDocument.Parse(xml);
        var responses = document.Descendants(DavNamespace + "response");

        foreach (var response in responses)
        {
            var href = response.Element(DavNamespace + "href")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(href))
            {
                continue;
            }

            var prop = response
                .Descendants(DavNamespace + "prop")
                .FirstOrDefault();
            if (prop is null)
            {
                continue;
            }

            var isCollection = prop
                .Descendants(DavNamespace + "resourcetype")
                .Descendants(DavNamespace + "collection")
                .Any();
            if (isCollection)
            {
                continue;
            }

            var modifiedRaw = prop.Element(DavNamespace + "getlastmodified")?.Value?.Trim();
            if (!DateTimeOffset.TryParse(modifiedRaw, out var modified))
            {
                continue;
            }

            if (modified.ToUniversalTime() >= cutoffUtc.ToUniversalTime())
            {
                continue;
            }

            await DeleteByHrefAsync(baseUrl, username, password, href);
        }
    }

    public Task DeleteFileAsync(
        string baseUrl,
        string username,
        string password,
        string remoteFilePath)
    {
        var uri = BuildUri(baseUrl, remoteFilePath);
        return DeleteUriAsync(uri, username, password);
    }

    private async Task EnsureDirectoryAsync(string baseUrl, string username, string password, string directoryPath)
    {
        var parts = directoryPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = new List<string>();

        foreach (var part in parts)
        {
            current.Add(part);
            var currentPath = string.Join('/', current);
            var uri = BuildUri(baseUrl, currentPath);

            using var response = await SendWithRetryAsync(() =>
            {
                var request = new HttpRequestMessage(new HttpMethod("MKCOL"), uri);
                ApplyBasicAuth(request, username, password);
                return Task.FromResult(request);
            }, $"WebDAV MKCOL: {uri}");
            if (response.IsSuccessStatusCode ||
                response.StatusCode == HttpStatusCode.MethodNotAllowed ||
                response.StatusCode == HttpStatusCode.Conflict)
            {
                continue;
            }

            var details = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"WebDAV directory creation failed ({(int)response.StatusCode} {response.ReasonPhrase}) for {uri}. {details}");
        }
    }

    private static string GetDirectoryPath(string filePath)
    {
        var normalized = filePath.Replace('\\', '/');
        var separatorIndex = normalized.LastIndexOf('/');
        return separatorIndex <= 0 ? string.Empty : normalized[..separatorIndex];
    }

    private static Uri BuildUri(string baseUrl, string remotePath)
    {
        var normalizedBase = baseUrl.EndsWith("/", StringComparison.Ordinal) ? baseUrl : $"{baseUrl}/";
        var escapedPath = string.Join("/",
            remotePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));
        return new Uri(new Uri(normalizedBase), escapedPath);
    }

    private async Task<string> RunPropfindAsync(Uri uri, string username, string password)
    {
        const string body = """
                            <?xml version="1.0" encoding="utf-8" ?>
                            <d:propfind xmlns:d="DAV:">
                              <d:prop>
                                <d:resourcetype />
                                <d:getlastmodified />
                              </d:prop>
                            </d:propfind>
                            """;

        using var response = await SendWithRetryAsync(
            () =>
            {
                var request = new HttpRequestMessage(new HttpMethod("PROPFIND"), uri)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/xml")
                };
                request.Headers.Add("Depth", "1");
                ApplyBasicAuth(request, username, password);
                return Task.FromResult(request);
            },
            $"WebDAV PROPFIND: {uri}");
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return string.Empty;
        }

        if (response.StatusCode != HttpStatusCode.MultiStatus && !response.IsSuccessStatusCode)
        {
            var details = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"WebDAV PROPFIND failed ({(int)response.StatusCode} {response.ReasonPhrase}) for {uri}. {details}");
        }

        return await response.Content.ReadAsStringAsync();
    }

    private async Task DeleteByHrefAsync(string baseUrl, string username, string password, string href)
    {
        Uri uri;
        if (Uri.TryCreate(href, UriKind.Absolute, out var absoluteUri))
        {
            uri = absoluteUri;
        }
        else
        {
            uri = new Uri(new Uri(baseUrl.EndsWith("/", StringComparison.Ordinal) ? baseUrl : $"{baseUrl}/"), href.TrimStart('/'));
        }

        await DeleteUriAsync(uri, username, password);
    }

    private async Task DeleteUriAsync(Uri uri, string username, string password)
    {
        using var response = await SendWithRetryAsync(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, uri);
            ApplyBasicAuth(request, username, password);
            return Task.FromResult(request);
        }, $"WebDAV DELETE: {uri}");
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
        {
            var details = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(
                $"WebDAV DELETE failed ({(int)response.StatusCode} {response.ReasonPhrase}) for {uri}. {details}");
        }
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        Func<Task<HttpRequestMessage>> requestFactory,
        string operationName)
    {
        return await RetryHelper.ExecuteAsync(async () =>
        {
            using var request = await requestFactory();
            var response = await Http.SendAsync(request);
            if (IsRetryableStatus(response.StatusCode))
            {
                response.Dispose();
                throw new RetryableException($"Transient HTTP status {(int)response.StatusCode} for {operationName}");
            }

            return response;
        }, _retryOptions, operationName);
    }

    private static bool IsRetryableStatus(HttpStatusCode status) =>
        status == HttpStatusCode.RequestTimeout ||
        status == HttpStatusCode.TooManyRequests ||
        (int)status >= 500;

    private static void ApplyBasicAuth(HttpRequestMessage request, string username, string password)
    {
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
    }
}
