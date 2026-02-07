namespace PodCleaner.Services;

public sealed class MediaDownloader
{
    private static readonly HttpClient Http = new();
    private readonly RetryOptions _retryOptions;

    public MediaDownloader(RetryOptions retryOptions)
    {
        _retryOptions = retryOptions;
    }

    public async Task DownloadAsync(string sourceUrl, string destinationPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        await RetryHelper.RunAsync(async () =>
        {
            await using var source = await Http.GetStreamAsync(sourceUrl);
            await using var destination = File.Create(destinationPath);
            await source.CopyToAsync(destination);
        }, _retryOptions, $"download media: {sourceUrl}");
    }
}
