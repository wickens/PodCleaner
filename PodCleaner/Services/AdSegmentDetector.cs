using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PodCleaner.Models;

namespace PodCleaner.Services;

public sealed class AdSegmentDetector
{
    private const int MaxTranscriptCharsForPrompt = 120_000;
    private static readonly HttpClient Http = new();

    public async Task<IReadOnlyList<AdTimeRange>> DetectRangesAsync(
        IReadOnlyList<AdKeywordRuleConfig> rules,
        TranscriptResult transcript,
        OpenAiConfig openAiConfig)
    {
        var apiKey = string.IsNullOrWhiteSpace(openAiConfig.ApiKey)
            ? Environment.GetEnvironmentVariable("OPENAI_API_KEY")
            : openAiConfig.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("OpenAI API key is required. Set openAi.apiKey or OPENAI_API_KEY.");
        }

        var transcriptText = BuildTranscriptText(transcript.Segments);
        if (string.IsNullOrWhiteSpace(transcriptText))
        {
            return Array.Empty<AdTimeRange>();
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, BuildChatCompletionsUrl(openAiConfig.BaseUrl));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = new StringContent(BuildRequestBody(rules, transcriptText, openAiConfig.Model), Encoding.UTF8, "application/json");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(10, openAiConfig.TimeoutSeconds)));
        var response = await Http.SendAsync(request, cts.Token);
        var body = await response.Content.ReadAsStringAsync(cts.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"OpenAI request failed ({(int)response.StatusCode} {response.ReasonPhrase}): {body}");
        }

        return ParseRanges(body);
    }

    private static string BuildChatCompletionsUrl(string baseUrl)
    {
        var root = baseUrl.Trim().TrimEnd('/');
        if (root.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return root;
        }

        return $"{root}/chat/completions";
    }

    private static string BuildRequestBody(IReadOnlyList<AdKeywordRuleConfig> rules, string transcriptText, string model)
    {
        var ruleList = string.Join(
            "\n",
            rules.Select((rule, i) =>
                $"{i + 1}. ruleName={SafeValue(rule.Name ?? "Ad segment")}; startPhrase={SafeValue(rule.StartPhrase)}; endPhrase={SafeValue(rule.EndPhrase)}; notes={SafeValue(rule.Notes ?? string.Empty)}"));

        var systemPrompt =
            "You identify ad segments in podcast transcripts. Return only strict JSON object with this shape: " +
            "{\"ranges\":[{\"ruleName\":\"string\",\"startSeconds\":number,\"endSeconds\":number,\"confidence\":number,\"reason\":\"short\"}]}. " +
            "If nothing matches, return {\"ranges\":[]}.";

        var userPrompt =
            "Find ad ranges using the rules below. Use transcript timestamps exactly from lines. " +
            "Each range must start where ad copy begins and end where ad copy ends.\n\n" +
            "Rules:\n" + ruleList + "\n\n" +
            "Transcript lines format: [start-end] text\n" +
            transcriptText;

        var payload = new
        {
            model,
            temperature = 0,
            response_format = new { type = "json_object" },
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPrompt }
            }
        };

        return JsonSerializer.Serialize(payload);
    }

    private static IReadOnlyList<AdTimeRange> ParseRanges(string responseBody)
    {
        using var rootDoc = JsonDocument.Parse(responseBody);
        var choices = rootDoc.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() == 0)
        {
            return Array.Empty<AdTimeRange>();
        }

        var content = choices[0].GetProperty("message").GetProperty("content").GetString();
        if (string.IsNullOrWhiteSpace(content))
        {
            return Array.Empty<AdTimeRange>();
        }

        using var contentDoc = JsonDocument.Parse(content);
        if (!contentDoc.RootElement.TryGetProperty("ranges", out var rangesElement) ||
            rangesElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<AdTimeRange>();
        }

        var parsed = new List<AdTimeRange>();
        foreach (var item in rangesElement.EnumerateArray())
        {
            if (!item.TryGetProperty("startSeconds", out var startElement) ||
                !item.TryGetProperty("endSeconds", out var endElement))
            {
                continue;
            }

            var start = startElement.GetDouble();
            var end = endElement.GetDouble();
            if (end - start < 0.25)
            {
                continue;
            }

            var ruleName = item.TryGetProperty("ruleName", out var ruleNameElement)
                ? ruleNameElement.GetString() ?? "Ad segment"
                : "Ad segment";
            var reason = item.TryGetProperty("reason", out var reasonElement)
                ? reasonElement.GetString() ?? string.Empty
                : string.Empty;
            var confidence = item.TryGetProperty("confidence", out var confidenceElement) && confidenceElement.ValueKind == JsonValueKind.Number
                ? confidenceElement.GetDouble()
                : 0;

            parsed.Add(new AdTimeRange(ruleName, start, end, confidence, reason));
        }

        return parsed;
    }

    private static string BuildTranscriptText(IReadOnlyList<TranscriptSegment> segments)
    {
        var builder = new StringBuilder();
        foreach (var segment in segments)
        {
            var line = $"[{segment.StartSeconds:F2}-{segment.EndSeconds:F2}] {segment.Text}\n";
            if (builder.Length + line.Length > MaxTranscriptCharsForPrompt)
            {
                break;
            }

            builder.Append(line);
        }

        return builder.ToString();
    }

    private static string SafeValue(string value) => value.Replace("\n", " ", StringComparison.Ordinal).Trim();
}

public sealed record AdTimeRange(string RuleName, double StartSeconds, double EndSeconds, double Confidence, string Reason);
