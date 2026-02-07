using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace PodCleaner.Services;

public sealed class AudioCleaner
{
    public async Task RemoveSponsorChaptersAsync(
        string inputFilePath,
        string outputFilePath,
        IReadOnlyCollection<string> chapterPrefixes)
    {
        var probe = await ProbeAsync(inputFilePath);
        var normalizedPrefixes = NormalizePrefixes(chapterPrefixes);
        var excludedRanges = probe.Chapters
            .Where(c => IsSponsorChapter(c.Title, normalizedPrefixes))
            .Select(c => new TimeRange(c.StartTime, c.EndTime))
            .ToList();

        await RemoveSectionsAsyncInternal(
            inputFilePath,
            outputFilePath,
            probe,
            excludedRanges,
            normalizedPrefixes);
    }

    public async Task RemoveSectionsAsync(
        string inputFilePath,
        string outputFilePath,
        IReadOnlyCollection<(double StartSeconds, double EndSeconds)> excludedRanges,
        IReadOnlyCollection<string>? chapterPrefixesToDrop = null)
    {
        var probe = await ProbeAsync(inputFilePath);
        var exclusions = excludedRanges
            .Select(static r => new TimeRange(r.StartSeconds, r.EndSeconds))
            .ToList();
        var normalizedPrefixes = NormalizePrefixes(chapterPrefixesToDrop ?? Array.Empty<string>());
        await RemoveSectionsAsyncInternal(
            inputFilePath,
            outputFilePath,
            probe,
            exclusions,
            normalizedPrefixes);
    }

    private async Task RemoveSectionsAsyncInternal(
        string inputFilePath,
        string outputFilePath,
        AudioProbeResult probe,
        IReadOnlyCollection<TimeRange> exclusions,
        IReadOnlyCollection<string> chapterPrefixesToDrop)
    {
        var mergedExclusions = NormalizeAndMergeRanges(exclusions, probe.DurationSeconds);

        if (mergedExclusions.Count == 0)
        {
            if (string.Equals(Path.GetExtension(inputFilePath), Path.GetExtension(outputFilePath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(inputFilePath, outputFilePath, overwrite: true);
                return;
            }

            await RunProcessAsync(
                "ffmpeg",
                $"-y -i \"{inputFilePath}\" -map 0:a -map 0:v? -map_metadata 0 -map_chapters 0 {BuildAudioCodecArgs(outputFilePath)} -c:v copy \"{outputFilePath}\"");
            return;
        }

        var keepRanges = BuildKeepRanges(mergedExclusions, probe.DurationSeconds);
        if (keepRanges.Count == 0)
        {
            throw new InvalidOperationException("All audio was excluded. Refusing to write an empty episode.");
        }

        var adjustedChapters = BuildAdjustedChapters(probe.Chapters, keepRanges, mergedExclusions, chapterPrefixesToDrop);
        var workDirectory = Path.Combine(Path.GetTempPath(), $"podcleaner-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDirectory);

        try
        {
            var stagingOutput = Path.Combine(workDirectory, $"audio{Path.GetExtension(outputFilePath)}");
            await BuildAudioWithoutSponsorSectionsAsync(inputFilePath, stagingOutput, keepRanges);

            var ffmetadataPath = Path.Combine(workDirectory, "chapters.ffmeta");
            await WriteFfMetadataAsync(ffmetadataPath, adjustedChapters);
            await RunProcessAsync("ffmpeg",
                $"-y -i \"{stagingOutput}\" -i \"{inputFilePath}\" -i \"{ffmetadataPath}\" " +
                $"-map 0:a -map 1:v? -map_metadata 1 -map_chapters 2 -c:a copy -c:v copy \"{outputFilePath}\"");
        }
        finally
        {
            if (Directory.Exists(workDirectory))
            {
                Directory.Delete(workDirectory, recursive: true);
            }
        }
    }

    private static async Task<AudioProbeResult> ProbeAsync(string filePath)
    {
        var json = await RunProcessAsync(
            "ffprobe",
            $"-v error -show_chapters -show_format -show_streams -print_format json \"{filePath}\"");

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

    private async Task BuildAudioWithoutSponsorSectionsAsync(string inputFilePath, string stagingOutputPath, List<TimeRange> keepRanges)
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
        await RunProcessAsync(
            "ffmpeg",
            $"-y -i \"{inputFilePath}\" -filter_complex \"{filter}\" -map \"[outa]\" {BuildAudioCodecArgs(stagingOutputPath)} \"{stagingOutputPath}\"");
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
        IReadOnlyCollection<string> chapterPrefixes)
    {
        var adjusted = new List<ChapterInfo>();
        foreach (var chapter in originalChapters)
        {
            if (IsSponsorChapter(chapter.Title, chapterPrefixes))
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

    private static bool IsSponsorChapter(string title, IReadOnlyCollection<string> prefixes) =>
        prefixes.Any(prefix => title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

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

    private static List<TimeRange> NormalizeAndMergeRanges(IReadOnlyCollection<TimeRange> ranges, double durationSeconds)
    {
        var normalized = ranges
            .Select(r => new TimeRange(
                Math.Max(0, Math.Min(durationSeconds, r.Start)),
                Math.Max(0, Math.Min(durationSeconds, r.End))))
            .Where(r => r.End - r.Start >= 0.25)
            .OrderBy(r => r.Start)
            .ToList();
        return MergeRanges(normalized);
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

    private static async Task<string> RunProcessAsync(string command, string arguments)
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

        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;

        if (process.ExitCode != 0)
        {
            var details = new StringBuilder();
            details.AppendLine($"Command failed: {command} {arguments}");
            if (!string.IsNullOrWhiteSpace(error))
            {
                details.AppendLine(error.Trim());
            }

            throw new InvalidOperationException(details.ToString().Trim());
        }

        return output;
    }

    private sealed record AudioProbeResult(double DurationSeconds, List<ChapterInfo> Chapters);
    private sealed record ChapterInfo(string Title, double StartTime, double EndTime, IReadOnlyDictionary<string, string> Tags);
    private sealed record TimeRange(double Start, double End);
}
