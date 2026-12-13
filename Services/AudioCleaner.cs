using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace PodcastStudio.Services;

public sealed class AudioProcessException(string command, int exitCode, string diagnostic)
    : Exception($"{command} exited with code {exitCode}. {diagnostic}");

public sealed class AudioCleaner(ILogger? logger = null)
{
    public async Task<bool> RemoveSponsorChaptersAsync(
        string inputFilePath,
        string outputFilePath,
        IReadOnlyCollection<string> chapterPrefixes,
        double afterChapterSeconds = 0,
        CancellationToken cancellationToken = default,
        string matchMode = "contains",
        Action<string, double?, double?>? report = null)
    {
        var normalizedPrefixes = NormalizePrefixes(chapterPrefixes);
        report?.Invoke("Reading chapter markers", null, null);
        var probe = await ProbeAsync(inputFilePath, cancellationToken);
        var excludedRanges = probe.Chapters
            .Where(c => IsSponsorChapter(c.Title, normalizedPrefixes, matchMode))
            .Select(c => new TimeRange(Math.Max(0, c.StartTime), Math.Min(probe.DurationSeconds, c.EndTime + afterChapterSeconds)))
            .Where(range => range.End > range.Start)
            .OrderBy(r => r.Start)
            .ToList();

        if (excludedRanges.Count == 0)
        {
            return false;
        }

        var mergedExclusions = MergeRanges(excludedRanges);
        var keepRanges = BuildKeepRanges(mergedExclusions, probe.DurationSeconds);
        if (keepRanges.Count == 0)
        {
            throw new InvalidOperationException("All audio was excluded. Refusing to write an empty episode.");
        }

        var adjustedChapters = BuildAdjustedChapters(probe.Chapters, keepRanges, mergedExclusions, normalizedPrefixes, matchMode);
        var workDirectory = Path.Combine(Path.GetTempPath(), $"podcleaner-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDirectory);

        try
        {
            var stagingOutput = Path.Combine(workDirectory, $"audio{Path.GetExtension(outputFilePath)}");
            report?.Invoke("Removing matching chapters", 0, null);
            await BuildAudioWithoutSponsorSectionsAsync(inputFilePath, stagingOutput, keepRanges, cancellationToken, report);

            var ffmetadataPath = Path.Combine(workDirectory, "chapters.ffmeta");
            await WriteFfMetadataAsync(ffmetadataPath, adjustedChapters);
            report?.Invoke("Writing adjusted chapter markers", null, null);
            await RunProcessAsync("ffmpeg",
                $"-y -i \"{stagingOutput}\" -i \"{inputFilePath}\" -i \"{ffmetadataPath}\" " +
                $"-map 0:a -map 1:v? -map_metadata 1 -map_chapters 2 -c:a copy -c:v copy \"{outputFilePath}\"", cancellationToken);
        }
        finally
        {
            if (Directory.Exists(workDirectory))
            {
                try { Directory.Delete(workDirectory, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { logger?.LogWarning("Could not remove temporary audio files: {ErrorType}, code 0x{Code:X8}", ex.GetType().Name, ex.HResult); }
            }
        }
        return true;
    }

    private static async Task<AudioProbeResult> ProbeAsync(string filePath, CancellationToken cancellationToken)
    {
        var json = await RunProcessAsync(
            "ffprobe",
            $"-v error -show_chapters -show_format -show_streams -print_format json \"{filePath}\"", cancellationToken);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var durationRaw = root.GetProperty("format").GetProperty("duration").GetString();
        if (!double.TryParse(durationRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var durationSeconds))
        {
            throw new InvalidOperationException("Unable to parse duration from ffprobe output.");
        }

        var chapters = new List<ChapterInfo>();
        if (root.TryGetProperty("chapters", out var chaptersElement))
        {
            foreach (var chapter in chaptersElement.EnumerateArray())
            {
                var title = string.Empty;
                if (chapter.TryGetProperty("tags", out var tags) && tags.TryGetProperty("title", out var titleElement))
                {
                    title = titleElement.GetString() ?? string.Empty;
                }
                var chapterTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (chapter.TryGetProperty("tags", out var allTags))
                {
                    foreach (var tag in allTags.EnumerateObject())
                    {
                        chapterTags[tag.Name] = tag.Value.GetString() ?? string.Empty;
                    }
                }

                var startRaw = chapter.GetProperty("start_time").GetString();
                var endRaw = chapter.GetProperty("end_time").GetString();

                if (!double.TryParse(startRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var start))
                {
                    continue;
                }

                if (!double.TryParse(endRaw, NumberStyles.Any, CultureInfo.InvariantCulture, out var end))
                {
                    continue;
                }

                chapters.Add(new ChapterInfo(title, start, end, chapterTags));
            }
        }

        return new AudioProbeResult(durationSeconds, chapters);
    }

    private async Task BuildAudioWithoutSponsorSectionsAsync(string inputFilePath, string stagingOutputPath, List<TimeRange> keepRanges, CancellationToken cancellationToken, Action<string, double?, double?>? report)
    {
        var parts = new List<string>(keepRanges.Count);
        for (var i = 0; i < keepRanges.Count; i++)
        {
            var range = keepRanges[i];
            parts.Add(
                $"[0:a]atrim=start={range.Start.ToString("F3", CultureInfo.InvariantCulture)}:end={range.End.ToString("F3", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[a{i}]");
        }

        var concatInputs = string.Concat(Enumerable.Range(0, keepRanges.Count).Select(i => $"[a{i}]"));
        var filter = string.Join(";", parts) + $";{concatInputs}concat=n={keepRanges.Count}:v=0:a=1[outa]";
        var outputDuration = keepRanges.Sum(range => range.End - range.Start);
        double? elapsedAudio = null;
        double? speed = null;
        await RunProcessAsync(
            "ffmpeg",
            $"-y -nostats -progress pipe:1 -i \"{inputFilePath}\" -filter_complex \"{filter}\" -map \"[outa]\" {BuildAudioCodecArgs(stagingOutputPath)} \"{stagingOutputPath}\"", cancellationToken,
            line =>
            {
                if ((line.StartsWith("out_time_us=", StringComparison.Ordinal) || line.StartsWith("out_time_ms=", StringComparison.Ordinal)) &&
                    long.TryParse(line.AsSpan("out_time_us=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds))
                    elapsedAudio = Math.Max(0, microseconds / 1_000_000d);
                else if (line.StartsWith("speed=", StringComparison.Ordinal))
                {
                    var value = line.AsSpan("speed=".Length).Trim();
                    if (value.EndsWith("x", StringComparison.Ordinal)) value = value[..^1];
                    speed = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) && parsed > 0 ? parsed : null;
                }
                else if (line.StartsWith("progress=", StringComparison.Ordinal) && elapsedAudio is not null)
                {
                    var remaining = speed is > 0 ? Math.Max(0, outputDuration - elapsedAudio.Value) / speed.Value : (double?)null;
                    report?.Invoke("Removing matching chapters", elapsedAudio.Value / outputDuration * 100, remaining);
                    speed = null;
                }
            });
    }

    private static string BuildAudioCodecArgs(string outputFilePath)
    {
        var extension = Path.GetExtension(outputFilePath).ToLowerInvariant();
        return extension switch
        {
            ".m4a" => "-c:a aac -b:a 160k",
            ".m4b" => "-c:a aac -b:a 160k",
            ".aac" => "-c:a aac -b:a 160k",
            ".mp4" => "-c:a aac -b:a 160k",
            _ => "-c:a libmp3lame -q:a 2"
        };
    }

    private static List<ChapterInfo> BuildAdjustedChapters(
        IReadOnlyList<ChapterInfo> originalChapters,
        IReadOnlyList<TimeRange> keepRanges,
        IReadOnlyList<TimeRange> exclusions,
        IReadOnlyCollection<string> chapterPrefixes,
        string matchMode)
    {
        var adjusted = new List<ChapterInfo>();
        foreach (var chapter in originalChapters)
        {
            if (IsSponsorChapter(chapter.Title, chapterPrefixes, matchMode))
            {
                continue;
            }

            foreach (var keep in keepRanges)
            {
                var start = Math.Max(chapter.StartTime, keep.Start);
                var end = Math.Min(chapter.EndTime, keep.End);
                if (end - start < 0.05)
                {
                    continue;
                }

                var newStart = MapOriginalToOutputTime(start, exclusions);
                var newEnd = MapOriginalToOutputTime(end, exclusions);
                if (newEnd - newStart < 0.05)
                {
                    continue;
                }

                adjusted.Add(new ChapterInfo(chapter.Title, newStart, newEnd, chapter.Tags));
            }
        }

        return adjusted.OrderBy(c => c.StartTime).ToList();
    }

    private static double MapOriginalToOutputTime(double originalTime, IReadOnlyList<TimeRange> exclusions)
    {
        var removedBefore = 0d;
        foreach (var range in exclusions)
        {
            if (originalTime >= range.End)
            {
                removedBefore += range.End - range.Start;
                continue;
            }

            if (originalTime > range.Start)
            {
                removedBefore += originalTime - range.Start;
            }

            break;
        }

        return originalTime - removedBefore;
    }

    private static async Task WriteFfMetadataAsync(string metadataPath, IReadOnlyList<ChapterInfo> chapters)
    {
        var builder = new StringBuilder();
        builder.AppendLine(";FFMETADATA1");

        foreach (var chapter in chapters)
        {
            builder.AppendLine("[CHAPTER]");
            builder.AppendLine("TIMEBASE=1/1000");
            builder.AppendLine($"START={(int)Math.Round(chapter.StartTime * 1000)}");
            builder.AppendLine($"END={(int)Math.Round(chapter.EndTime * 1000)}");

            var tags = new Dictionary<string, string>(chapter.Tags, StringComparer.OrdinalIgnoreCase);
            if (!tags.ContainsKey("title") && !string.IsNullOrWhiteSpace(chapter.Title))
            {
                tags["title"] = chapter.Title;
            }

            foreach (var tag in tags)
            {
                if (string.IsNullOrWhiteSpace(tag.Key))
                {
                    continue;
                }

                builder.AppendLine($"{EscapeFfmetadata(tag.Key)}={EscapeFfmetadata(tag.Value)}");
            }
        }

        await File.WriteAllTextAsync(metadataPath, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string EscapeFfmetadata(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("=", "\\=", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace("#", "\\#", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal);

    private static IReadOnlyCollection<string> NormalizePrefixes(IReadOnlyCollection<string> prefixes)
    {
        return prefixes
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Select(static p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsSponsorChapter(string title, IReadOnlyCollection<string> prefixes, string matchMode) =>
        prefixes.Any(prefix => matchMode == "starts-with"
            ? title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            : title.Contains(prefix, StringComparison.OrdinalIgnoreCase));

    private static List<TimeRange> MergeRanges(List<TimeRange> ranges)
    {
        if (ranges.Count == 0)
        {
            return new List<TimeRange>();
        }

        var merged = new List<TimeRange> { ranges[0] };
        for (var i = 1; i < ranges.Count; i++)
        {
            var current = ranges[i];
            var last = merged[^1];
            if (current.Start <= last.End)
            {
                merged[^1] = new TimeRange(last.Start, Math.Max(last.End, current.End));
            }
            else
            {
                merged.Add(current);
            }
        }

        return merged;
    }

    private static List<TimeRange> BuildKeepRanges(List<TimeRange> exclusions, double durationSeconds)
    {
        var keep = new List<TimeRange>();
        var cursor = 0d;
        foreach (var exclusion in exclusions)
        {
            if (exclusion.Start > cursor)
            {
                keep.Add(new TimeRange(cursor, exclusion.Start));
            }
            cursor = Math.Max(cursor, exclusion.End);
        }

        if (cursor < durationSeconds)
        {
            keep.Add(new TimeRange(cursor, durationSeconds));
        }

        return keep.Where(r => (r.End - r.Start) >= 0.25).ToList();
    }

    private static async Task<string> RunProcessAsync(string command, string arguments, CancellationToken cancellationToken, Action<string>? onOutput = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = command,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Unable to start command: {command}");

        async Task<string> ReadOutputAsync()
        {
            if (onOutput is null) return await process.StandardOutput.ReadToEndAsync();
            var output = new StringBuilder();
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync()) is not null)
            {
                onOutput(line);
                output.AppendLine(line);
            }
            return output.ToString();
        }
        var outputTask = ReadOutputAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        var output = await outputTask;
        var error = await errorTask;

        if (process.ExitCode != 0)
        {
            var diagnostic = error.Contains("No space left on device", StringComparison.OrdinalIgnoreCase) ? "Temporary storage is full." :
                error.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ? "Access to an audio file was denied." :
                error.Contains("Input/output error", StringComparison.OrdinalIgnoreCase) ? "A storage input/output error occurred." :
                error.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase) ? "The audio file contains invalid or unsupported data." :
                process.ExitCode is 137 or -9 ? "The process was killed; check system and container memory logs." :
                "Check storage, audio format and system logs.";
            throw new AudioProcessException(command, process.ExitCode, diagnostic);
        }

        return output;
    }

    private sealed record AudioProbeResult(double DurationSeconds, List<ChapterInfo> Chapters);
    private sealed record ChapterInfo(string Title, double StartTime, double EndTime, IReadOnlyDictionary<string, string> Tags);
    private sealed record TimeRange(double Start, double End);
}
