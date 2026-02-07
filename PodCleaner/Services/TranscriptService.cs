using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using PodCleaner.Models;

namespace PodCleaner.Services;

public sealed class TranscriptService
{
    private static readonly Regex TimePattern = new(
        @"(?<start>\d{2}:\d{2}:\d{2},\d{3})\s+-->\s+(?<end>\d{2}:\d{2}:\d{2},\d{3})",
        RegexOptions.Compiled);

    public async Task<TranscriptResult> TranscribeAsync(
        string audioFilePath,
        string workDirectory,
        WhisperCppConfig whisperConfig)
    {
        Directory.CreateDirectory(workDirectory);
        var outputBase = Path.Combine(workDirectory, "transcript");
        var args =
            $"-m \"{whisperConfig.ModelPath}\" -f \"{audioFilePath}\" -l \"{whisperConfig.Language}\" -osrt -of \"{outputBase}\" -t {Math.Max(1, whisperConfig.Threads)}";
        if (!string.IsNullOrWhiteSpace(whisperConfig.ExtraArgs))
        {
            args += $" {whisperConfig.ExtraArgs}";
        }

        await RunProcessAsync(whisperConfig.Command, args);

        var srtPath = $"{outputBase}.srt";
        if (!File.Exists(srtPath))
        {
            throw new InvalidOperationException($"whisper-cpp did not produce transcript file: {srtPath}");
        }

        var segments = await ParseSrtAsync(srtPath);
        if (segments.Count == 0)
        {
            throw new InvalidOperationException("whisper-cpp transcript was empty.");
        }

        return new TranscriptResult(segments);
    }

    private static async Task<List<TranscriptSegment>> ParseSrtAsync(string srtPath)
    {
        var text = await File.ReadAllTextAsync(srtPath);
        var blocks = text
            .Split(new[] { "\r\n\r\n", "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        var segments = new List<TranscriptSegment>(blocks.Count);
        foreach (var block in blocks)
        {
            var lines = block
                .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();

            if (lines.Count < 2)
            {
                continue;
            }

            var timeLineIndex = lines.FindIndex(l => l.Contains("-->", StringComparison.Ordinal));
            if (timeLineIndex < 0)
            {
                continue;
            }

            var match = TimePattern.Match(lines[timeLineIndex]);
            if (!match.Success)
            {
                continue;
            }

            if (!TryParseSrtTime(match.Groups["start"].Value, out var startSeconds) ||
                !TryParseSrtTime(match.Groups["end"].Value, out var endSeconds))
            {
                continue;
            }

            var contentLines = lines.Skip(timeLineIndex + 1).ToList();
            if (contentLines.Count == 0)
            {
                continue;
            }

            var content = string.Join(" ", contentLines).Trim();
            if (string.IsNullOrWhiteSpace(content) || endSeconds <= startSeconds)
            {
                continue;
            }

            segments.Add(new TranscriptSegment(startSeconds, endSeconds, content));
        }

        return segments;
    }

    private static bool TryParseSrtTime(string value, out double seconds)
    {
        seconds = 0;
        if (!TimeSpan.TryParseExact(value, @"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture, out var time))
        {
            return false;
        }

        seconds = time.TotalSeconds;
        return true;
    }

    private static async Task RunProcessAsync(string command, string arguments)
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
            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
            throw new InvalidOperationException($"Command failed: {command} {arguments}\n{detail}".Trim());
        }
    }
}

public sealed record TranscriptResult(IReadOnlyList<TranscriptSegment> Segments);
public sealed record TranscriptSegment(double StartSeconds, double EndSeconds, string Text);
