using System.Diagnostics;
using PodCleaner.Models;

namespace PodCleaner.Services;

public sealed class PodCleanerApp
{
    private readonly AppConfig _config;
    private readonly FeedReader _feedReader;
    private readonly MediaDownloader _mediaDownloader;
    private readonly AudioCleaner _audioCleaner;
    private readonly TranscriptService _transcriptService;
    private readonly AdSegmentDetector _adSegmentDetector;
    private readonly StateStore _stateStore;
    private readonly RssWriter _rssWriter;
    private readonly WebDavUploader _webDavUploader;
    private readonly RetryOptions _retryOptions;

    private PodCleanerApp(AppConfig config)
    {
        _config = config;
        _retryOptions = new RetryOptions
        {
            MaxAttempts = Math.Max(1, config.NetworkRetryCount),
            BaseDelaySeconds = Math.Max(1, config.NetworkRetryDelaySeconds)
        };
        _feedReader = new FeedReader(_retryOptions);
        _mediaDownloader = new MediaDownloader(_retryOptions);
        _audioCleaner = new AudioCleaner();
        _transcriptService = new TranscriptService();
        _adSegmentDetector = new AdSegmentDetector();
        _stateStore = new StateStore(config.StateFilePath);
        _rssWriter = new RssWriter();
        _webDavUploader = new WebDavUploader(_retryOptions);
    }

    public static async Task<PodCleanerApp> CreateAsync(string configPath)
    {
        var config = await AppConfig.LoadAsync(configPath);
        return new PodCleanerApp(config);
    }

    public async Task RunAsync()
    {
        ValidateGlobalConfig();
        using var runLock = SingleInstanceLock.Acquire(_config.LockFilePath);
        await EnsurePreflightAsync(_config);

        Directory.CreateDirectory(_config.TempDirectory);
        var state = await _stateStore.LoadAsync();
        var retentionCutoffUtc = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, _config.MediaRetentionDays));

        foreach (var podcast in _config.Podcasts)
        {
            ValidatePodcastConfig(podcast);
            Console.WriteLine($"Processing podcast: {podcast.Name}");
            await ProcessPodcastAsync(podcast, state, retentionCutoffUtc);
        }

        await _stateStore.SaveAsync(state);
    }

    private async Task ProcessPodcastAsync(PodcastConfig podcastConfig, ProcessedState state, DateTimeOffset retentionCutoffUtc)
    {
        var podcastState = GetPodcastState(state, podcastConfig.Name);
        var podcastKey = SlugifyForPath(podcastConfig.Name);
        var outputDirectory = ResolvePodcastOutputDirectory(podcastConfig, podcastKey);
        Directory.CreateDirectory(outputDirectory);
        var mediaBaseUrl = JoinUrlPath(_config.PublicMediaBaseUrl, podcastKey).TrimEnd('/');
        var outputFeedFileName = podcastConfig.OutputFeedFileName ?? "feed.xml";
        var outputFeedPath = Path.Combine(outputDirectory, outputFeedFileName);
        var chapterPrefixes = podcastConfig.GetChapterPrefixes();
        var adKeywordRules = podcastConfig.GetAdKeywordRules();

        await ApplyRetentionPolicyAsync(outputDirectory, podcastConfig, podcastState, podcastKey, retentionCutoffUtc);

        var feed = await _feedReader.ReadAsync(podcastConfig.FeedUrl);
        var newestEpisodes = feed.Episodes
            .OrderByDescending(e => e.PublishDateUtc)
            .Take(Math.Max(1, podcastConfig.EpisodesToProcess))
            .ToList();

        var anyNewProcessed = false;
        foreach (var episode in newestEpisodes)
        {
            if (podcastState.Episodes.ContainsKey(episode.Id))
            {
                Console.WriteLine($"Skipping already processed episode: {episode.Title}");
                continue;
            }

            Console.WriteLine($"Cleaning episode: {episode.Title}");
            var stopwatch = Stopwatch.StartNew();
            var processedEpisode = await ProcessEpisodeAsync(
                outputDirectory,
                podcastConfig,
                episode,
                podcastState,
                chapterPrefixes,
                adKeywordRules);
            stopwatch.Stop();
            Console.WriteLine($"Cleaned in {stopwatch.Elapsed.TotalSeconds:F2}s: {episode.Title}");
            anyNewProcessed = true;

            if (_config.WebDav is not null)
            {
                await UploadEpisodeMediaAsync(_config.WebDav, podcastKey, processedEpisode);
            }

            await _rssWriter.WriteAsync(feed, outputFeedPath, mediaBaseUrl, podcastState.Episodes);
            if (_config.WebDav is not null)
            {
                await UploadFeedAsync(_config.WebDav, podcastKey, outputFeedPath);
            }
        }

        if (!anyNewProcessed)
        {
            await _rssWriter.WriteAsync(feed, outputFeedPath, mediaBaseUrl, podcastState.Episodes);
            if (_config.WebDav is not null)
            {
                await UploadFeedAsync(_config.WebDav, podcastKey, outputFeedPath);
            }
        }
    }

    private async Task ApplyRetentionPolicyAsync(
        string outputDirectory,
        PodcastConfig podcastConfig,
        PodcastState podcastState,
        string podcastKey,
        DateTimeOffset retentionCutoffUtc)
    {
        var expired = podcastState.Episodes.Values
            .Where(e => e.ProcessedAtUtc < retentionCutoffUtc)
            .Select(e => e.EpisodeId)
            .ToList();

        foreach (var episodeId in expired)
        {
            if (!podcastState.Episodes.TryGetValue(episodeId, out var record))
            {
                continue;
            }

            var localPath = Path.Combine(outputDirectory, record.OutputFileName);
            if (File.Exists(localPath))
            {
                File.Delete(localPath);
            }

            if (_config.WebDav is not null)
            {
                var remoteMediaPath = JoinRemotePath(
                    JoinRemotePath(_config.WebDav.RemoteMediaDirectory, podcastKey),
                    record.OutputFileName);
                await _webDavUploader.DeleteFileAsync(
                    _config.WebDav.BaseUrl,
                    _config.WebDav.Username,
                    _config.WebDav.Password,
                    remoteMediaPath);
            }

            podcastState.Episodes.Remove(episodeId);
        }

        var knownOutputFiles = new HashSet<string>(
            podcastState.Episodes.Values.Select(v => v.OutputFileName),
            StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.EnumerateFiles(outputDirectory))
        {
            if (string.Equals(Path.GetFileName(file), podcastConfig.OutputFeedFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fileName = Path.GetFileName(file);
            if (knownOutputFiles.Contains(fileName))
            {
                continue;
            }

            var lastWriteUtc = File.GetLastWriteTimeUtc(file);
            if (lastWriteUtc < retentionCutoffUtc.UtcDateTime)
            {
                File.Delete(file);
            }
        }

        if (_config.WebDav is not null)
        {
            var mediaRemoteDir = JoinRemotePath(_config.WebDav.RemoteMediaDirectory, podcastKey);
            await _webDavUploader.DeleteFilesOlderThanAsync(
                _config.WebDav.BaseUrl,
                _config.WebDav.Username,
                _config.WebDav.Password,
                mediaRemoteDir,
                retentionCutoffUtc);
        }
    }

    private async Task<ProcessedEpisodeResult> ProcessEpisodeAsync(
        string outputDirectory,
        PodcastConfig podcastConfig,
        PodcastEpisode episode,
        PodcastState podcastState,
        IReadOnlyCollection<string> chapterPrefixes,
        IReadOnlyList<AdKeywordRuleConfig> adKeywordRules)
    {
        var episodeTempDirectory = Path.Combine(_config.TempDirectory, $"{SlugifyForPath(podcastConfig.Name)}-{SanitizeFileName(episode.Id)}");
        Directory.CreateDirectory(episodeTempDirectory);
        try
        {
            var sourceExtension = DetectSourceExtension(episode.EnclosureUrl);
            var sourceFileName = $"{SanitizeFileName(episode.Title)}-source{sourceExtension}";
            var sourceFilePath = Path.Combine(episodeTempDirectory, sourceFileName);
            await _mediaDownloader.DownloadAsync(episode.EnclosureUrl, sourceFilePath);

            var outputExtension = NormalizeOutputExtension(sourceExtension);
            var outputFileName = $"{SanitizeFileName(episode.Title)}-{ShortHash(episode.Id)}{outputExtension}";
            var outputFilePath = Path.Combine(outputDirectory, outputFileName);

            if (adKeywordRules.Count > 0)
            {
                var whisperConfig = _config.WhisperCpp
                    ?? throw new InvalidOperationException("whisperCpp config is required when using adKeywordRules.");
                var openAiConfig = _config.OpenAi
                    ?? throw new InvalidOperationException("openAi config is required when using adKeywordRules.");

                Console.WriteLine($"Transcribing episode with whisper-cpp: {episode.Title}");
                var transcriptWorkDirectory = Path.Combine(episodeTempDirectory, "transcript");
                var transcript = await _transcriptService.TranscribeAsync(sourceFilePath, transcriptWorkDirectory, whisperConfig);
                Console.WriteLine($"Transcript segments: {transcript.Segments.Count}");

                Console.WriteLine($"Detecting ad ranges with OpenAI: {episode.Title}");
                var adRanges = await _adSegmentDetector.DetectRangesAsync(adKeywordRules, transcript, openAiConfig);
                Console.WriteLine($"Detected ad ranges: {adRanges.Count}");
                foreach (var range in adRanges)
                {
                    Console.WriteLine(
                        $"  - {range.RuleName}: {range.StartSeconds:F2}s -> {range.EndSeconds:F2}s (confidence {range.Confidence:F2})");
                }

                var exclusions = adRanges
                    .Select(static r => (r.StartSeconds, r.EndSeconds))
                    .ToList();
                await _audioCleaner.RemoveSectionsAsync(sourceFilePath, outputFilePath, exclusions);
            }
            else
            {
                await _audioCleaner.RemoveSponsorChaptersAsync(sourceFilePath, outputFilePath, chapterPrefixes);
            }

            var outputContentType = DetectContentType(outputExtension, episode.EnclosureType);
            var outputFileSize = new FileInfo(outputFilePath).Length;
            podcastState.Episodes[episode.Id] = new EpisodeStateRecord
            {
                EpisodeId = episode.Id,
                OutputFileName = outputFileName,
                OutputFileSize = outputFileSize,
                EnclosureContentType = outputContentType,
                ProcessedAtUtc = DateTimeOffset.UtcNow
            };

            return new ProcessedEpisodeResult(outputFileName, outputFilePath, outputContentType);
        }
        finally
        {
            if (Directory.Exists(episodeTempDirectory))
            {
                Directory.Delete(episodeTempDirectory, recursive: true);
            }
        }
    }

    private async Task UploadEpisodeMediaAsync(WebDavConfig webDav, string podcastKey, ProcessedEpisodeResult episode)
    {
        var remoteMediaDir = JoinRemotePath(webDav.RemoteMediaDirectory, podcastKey);
        var remoteMediaPath = JoinRemotePath(remoteMediaDir, episode.FileName);
        await _webDavUploader.UploadFileAsync(
            webDav.BaseUrl,
            webDav.Username,
            webDav.Password,
            remoteMediaPath,
            episode.LocalPath,
            episode.ContentType);
    }

    private async Task UploadFeedAsync(WebDavConfig webDav, string podcastKey, string localFeedPath)
    {
        var remoteFeedPath = JoinRemotePath(webDav.RemoteFeedDirectory, $"{podcastKey}.rss");
        await _webDavUploader.UploadFileAsync(
            webDav.BaseUrl,
            webDav.Username,
            webDav.Password,
            remoteFeedPath,
            localFeedPath,
            "application/rss+xml");
    }

    private void ValidatePodcastConfig(PodcastConfig podcast)
    {
        if (string.IsNullOrWhiteSpace(podcast.Name))
        {
            throw new InvalidOperationException("Podcast name cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(podcast.FeedUrl))
        {
            throw new InvalidOperationException($"Podcast '{podcast.Name}' is missing FeedUrl.");
        }

        if (string.IsNullOrWhiteSpace(_config.PublicMediaBaseUrl))
        {
            throw new InvalidOperationException("Config is missing PublicMediaBaseUrl.");
        }

        if (_config.WebDav is not null)
        {
            if (string.IsNullOrWhiteSpace(_config.WebDav.BaseUrl) ||
                string.IsNullOrWhiteSpace(_config.WebDav.Username) ||
                string.IsNullOrWhiteSpace(_config.WebDav.Password) ||
                string.IsNullOrWhiteSpace(_config.WebDav.RemoteFeedDirectory) ||
                string.IsNullOrWhiteSpace(_config.WebDav.RemoteMediaDirectory))
            {
                throw new InvalidOperationException("Global WebDav settings are incomplete.");
            }
        }

        if (podcast.EpisodesToProcess < 1)
        {
            throw new InvalidOperationException($"Podcast '{podcast.Name}' must have EpisodesToProcess >= 1.");
        }

        if (!Uri.TryCreate(podcast.FeedUrl, UriKind.Absolute, out var feedUri) ||
            (feedUri.Scheme != Uri.UriSchemeHttp && feedUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Podcast '{podcast.Name}' has an invalid FeedUrl: {podcast.FeedUrl}");
        }

        var adKeywordRules = podcast.GetAdKeywordRules();
        if (adKeywordRules.Count == 0)
        {
            return;
        }

        foreach (var rule in adKeywordRules)
        {
            if (string.IsNullOrWhiteSpace(rule.StartPhrase) || string.IsNullOrWhiteSpace(rule.EndPhrase))
            {
                throw new InvalidOperationException($"Podcast '{podcast.Name}' has an invalid adKeywordRules entry.");
            }
        }

        if (podcast.GetChapterPrefixes().Count > 0)
        {
            Console.WriteLine(
                $"Podcast '{podcast.Name}' has both sponsorChapterPrefixes and adKeywordRules. " +
                "adKeywordRules take precedence.");
        }
    }

    private void ValidateGlobalConfig()
    {
        if (string.IsNullOrWhiteSpace(_config.TempDirectory))
        {
            throw new InvalidOperationException("Config TempDirectory cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(_config.OutputBaseDirectory))
        {
            throw new InvalidOperationException("Config OutputBaseDirectory cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(_config.StateFilePath))
        {
            throw new InvalidOperationException("Config StateFilePath cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(_config.LockFilePath))
        {
            throw new InvalidOperationException("Config LockFilePath cannot be empty.");
        }

        if (_config.MediaRetentionDays < 1 || _config.MediaRetentionDays > 3650)
        {
            throw new InvalidOperationException("Config MediaRetentionDays must be between 1 and 3650.");
        }

        if (_config.NetworkRetryCount < 1 || _config.NetworkRetryCount > 10)
        {
            throw new InvalidOperationException("Config NetworkRetryCount must be between 1 and 10.");
        }

        if (_config.NetworkRetryDelaySeconds < 1 || _config.NetworkRetryDelaySeconds > 120)
        {
            throw new InvalidOperationException("Config NetworkRetryDelaySeconds must be between 1 and 120.");
        }

        if (!Uri.TryCreate(_config.PublicMediaBaseUrl, UriKind.Absolute, out var mediaUri) ||
            (mediaUri.Scheme != Uri.UriSchemeHttp && mediaUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Config PublicMediaBaseUrl is invalid: {_config.PublicMediaBaseUrl}");
        }

        if (_config.WebDav is not null)
        {
            if (!Uri.TryCreate(_config.WebDav.BaseUrl, UriKind.Absolute, out var webDavUri) ||
                (webDavUri.Scheme != Uri.UriSchemeHttp && webDavUri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException($"WebDav BaseUrl is invalid: {_config.WebDav.BaseUrl}");
            }
        }

        if (!RequiresTranscriptAdDetection())
        {
            return;
        }

        if (_config.WhisperCpp is null)
        {
            throw new InvalidOperationException("whisperCpp config is required when any podcast uses adKeywordRules.");
        }

        if (string.IsNullOrWhiteSpace(_config.WhisperCpp.ModelPath))
        {
            throw new InvalidOperationException("whisperCpp.modelPath is required when using adKeywordRules.");
        }

        if (_config.OpenAi is null)
        {
            throw new InvalidOperationException("openAi config is required when any podcast uses adKeywordRules.");
        }
    }

    private static async Task EnsurePreflightAsync(AppConfig config)
    {
        await EnsureCommandWorksAsync("ffmpeg", "-version");
        await EnsureCommandWorksAsync("ffprobe", "-version");
        if (config.Podcasts.Any(p => p.GetAdKeywordRules().Count > 0))
        {
            var whisperCommand = config.WhisperCpp?.Command ?? "whisper-cli";
            await EnsureCommandWorksAsync(whisperCommand, "--help", allowNonZeroExit: true);
        }
    }

    private static async Task EnsureCommandWorksAsync(string command, string args, bool allowNonZeroExit = false)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Unable to execute required command: {command}");
        await process.WaitForExitAsync();
        if (!allowNonZeroExit && process.ExitCode != 0)
        {
            var error = await process.StandardError.ReadToEndAsync();
            throw new InvalidOperationException($"{command} preflight failed: {error}".Trim());
        }
    }

    private bool RequiresTranscriptAdDetection() =>
        _config.Podcasts.Any(p => p.GetAdKeywordRules().Count > 0);

    private static PodcastState GetPodcastState(ProcessedState state, string podcastName)
    {
        if (!state.Podcasts.TryGetValue(podcastName, out var podcastState))
        {
            podcastState = new PodcastState();
            state.Podcasts[podcastName] = podcastState;
        }

        return podcastState;
    }

    private static string SlugifyForPath(string value)
    {
        var chars = value.ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        var normalized = new string(chars).Trim('-');
        while (normalized.Contains("--", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("--", "-", StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(normalized) ? "podcast" : normalized;
    }

    private static string SanitizeFileName(string value)
    {
        var chars = value.ToLowerInvariant()
            .Select(static c => c <= 127 && char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        var normalized = new string(chars).Trim('-');
        while (normalized.Contains("--", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("--", "-", StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(normalized) ? "episode" : normalized;
    }

    private static string ShortHash(string value)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes[..4]).ToLowerInvariant();
    }

    private static string DetectSourceExtension(string enclosureUrl)
    {
        if (!Uri.TryCreate(enclosureUrl, UriKind.Absolute, out var uri))
        {
            return ".mp3";
        }

        var extension = Path.GetExtension(uri.AbsolutePath);
        return string.IsNullOrWhiteSpace(extension) ? ".mp3" : extension.ToLowerInvariant();
    }

    private static string NormalizeOutputExtension(string sourceExtension)
    {
        return sourceExtension switch
        {
            ".m4a" => ".m4a",
            ".m4b" => ".m4b",
            ".aac" => ".m4a",
            ".mp3" => ".mp3",
            _ => ".mp3"
        };
    }

    private static string DetectContentType(string outputExtension, string originalContentType)
    {
        if (!string.IsNullOrWhiteSpace(originalContentType))
        {
            if (outputExtension == ".mp3")
            {
                return "audio/mpeg";
            }

            if (outputExtension is ".m4a" or ".m4b")
            {
                return "audio/mp4";
            }
        }

        return outputExtension switch
        {
            ".m4a" => "audio/mp4",
            ".m4b" => "audio/mp4",
            _ => "audio/mpeg"
        };
    }

    private static string JoinRemotePath(string left, string right)
    {
        var leftTrimmed = left.Trim().TrimEnd('/');
        var rightTrimmed = right.Trim().TrimStart('/');
        return $"{leftTrimmed}/{rightTrimmed}";
    }

    private static string JoinUrlPath(string baseUrl, string segment)
    {
        var baseTrimmed = baseUrl.Trim().TrimEnd('/');
        var segTrimmed = segment.Trim().TrimStart('/');
        return $"{baseTrimmed}/{segTrimmed}";
    }

    private string ResolvePodcastOutputDirectory(PodcastConfig podcastConfig, string podcastKey)
    {
        if (!string.IsNullOrWhiteSpace(podcastConfig.OutputDirectory))
        {
            return podcastConfig.OutputDirectory;
        }

        return Path.Combine(_config.OutputBaseDirectory, podcastKey);
    }

    private sealed record ProcessedEpisodeResult(string FileName, string LocalPath, string ContentType);
}
