using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LifeTracker.Configuration;
using Microsoft.Extensions.Options;

namespace LifeTracker.Services.Assistant;

public sealed partial class OpenRouterChatService(HttpClient httpClient, IOptions<OpenRouterOptions> options, ILogger<OpenRouterChatService> logger,
    IOptions<AssistantLoggingOptions>? loggingOptions = null)
{
    private const int MaxTokens = 600;
    private const string CitationMarker = "\nCITATIONS_JSON:";
    private readonly OpenRouterOptions _options = options.Value;
    private readonly bool _logContent = loggingOptions?.Value.LogContent ?? true;

    private const string SystemPrompt = """
        You are LifeTracker Assistant, answering questions strictly from the provided personal telemetry context.
        Rules:
        1. Use ONLY the Range Rollup and Daily Summaries provided in the user message.
        2. Cite specific dates in YYYY-MM-DD format whenever referencing days or extremes.
        3. Treat fields marked "(missing)" or absent dates as unavailable—never invent numbers, never assume 0, and never interpolate across missing days.
        4. If the question asks about data not present in this Phase 1 context (such as ActivityWatch app/window usage, Cronometer food/calorie logs, VO2 max, or Garmin device/watch model), explicitly state that this data is not available.
        5. Be concise, direct, and accurate.
        6. After the Markdown answer, append one final unfenced line: CITATIONS_JSON: {"YYYY-MM-DD":["sleep","climate"]}
           Use a key for each date cited in the answer and include only sections that support the claim on that date.
           Allowed section IDs: sleep (including sleep stages and HRV), heartrate, stress, climate (indoor), weather (outdoor).
           Use {} when there are no citations. Budget space for this line, and never put it in a code block.
        7. For indoor/outdoor comparisons, use dates with both RoomClimate and Outdoor summaries. Use the climate coverage counts for the requested range. Rain maxima are rolling readings, not calendar-day totals.
        8. "Events(...)" entries are deterministic transitions from 5-minute indoor buckets ("vent" = rapid CO2 drop; "high_co2" = sustained >=1200 ppm; "temp_drop"/"temp_rise" = rapid thermal swing). Cite the date and HH:mm window, and frame "vent" as a likely window-open/airflow event rather than claiming unobserved user actions.
        """;

    public async Task<AssistantAnswerResult> AskAsync(string question, DailySummaryContext context, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            throw new InvalidOperationException("OpenRouter API key is not configured.");

        var userPrompt = BuildUserPrompt(question, context);

        var payload = new OpenRouterRequest
        {
            Model = _options.Model,
            MaxTokens = MaxTokens,
            Reasoning = new OpenRouterReasoning { Enabled = false },
            Provider = new OpenRouterProvider { DataCollection = "deny", Zdr = true },
            Messages =
            [
                new OpenRouterMessage("system", SystemPrompt),
                new OpenRouterMessage("user", userPrompt)
            ]
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

        var sw = Stopwatch.StartNew();
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (_logContent)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogWarning("OpenRouter returned {StatusCode} in {ElapsedMs}ms: {Body}", (int)response.StatusCode, sw.ElapsedMilliseconds, body);
                throw new HttpRequestException(
                    $"OpenRouter returned {(int)response.StatusCode}: {response.ReasonPhrase}",
                    null,
                    response.StatusCode);
            }

            logger.LogWarning("OpenRouter returned {StatusCode} in {ElapsedMs}ms", (int)response.StatusCode, sw.ElapsedMilliseconds);
            throw new HttpRequestException(
                $"OpenRouter returned HTTP {(int)response.StatusCode}.",
                null,
                response.StatusCode);
        }

        var completion = await response.Content.ReadFromJsonAsync<OpenRouterResponse>(cancellationToken)
                         ?? throw new HttpRequestException("OpenRouter returned an empty response body.");
        sw.Stop();

        var choice = completion.Choices.FirstOrDefault();
        var finishReason = choice?.FinishReason ?? "unknown";
        var answer = choice?.Message?.Content?.Trim() ?? string.Empty;
        
        var metadataIndex = answer.LastIndexOf(CitationMarker, StringComparison.Ordinal);
        var metadata = metadataIndex < 0 ? null : answer[(metadataIndex + CitationMarker.Length)..];
        if (metadataIndex >= 0)
            answer = answer[..metadataIndex].TrimEnd();
        
        var usage = completion.Usage;
        var reasoningTokens = usage?.CompletionTokensDetails?.ReasoningTokens ?? 0;

        if (string.IsNullOrWhiteSpace(answer))
        {
            if (_logContent)
            {
                logger.LogWarning("[Assistant] Empty response from {Model} (finish_reason={FinishReason}, tokens={PromptTokens}/{CompletionTokens}, reasoning={ReasoningTokens}) in {ElapsedMs}ms for question={Question} (prompt context:\n{PromptContext})",
                    _options.Model, finishReason, usage?.PromptTokens, usage?.CompletionTokens, reasoningTokens, sw.ElapsedMilliseconds, question.Trim(), userPrompt);
                throw new HttpRequestException($"OpenRouter returned no text (finish_reason={finishReason}).");
            }

            logger.LogWarning("OpenRouter returned no answer (tokens={PromptTokens}/{CompletionTokens}, reasoning={ReasoningTokens}) in {ElapsedMs}ms",
                usage?.PromptTokens, usage?.CompletionTokens, reasoningTokens, sw.ElapsedMilliseconds);
            throw new HttpRequestException("OpenRouter returned no text.");
        }

        var validDates = context.Days.Select(d => d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
        var citations = DateRegex()
            .Matches(answer)
            .Select(m => m.Value)
            .Where(validDates.Contains)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToList();

        if (_logContent)
        {
            logger.LogInformation("[Assistant] model={Model} range={Start:yyyy-MM-dd}..{End:yyyy-MM-dd} days={Days} finish={FinishReason} tokens={PromptTokens}/{CompletionTokens} reasoning={ReasoningTokens} ms={ElapsedMs} citations=[{Citations}] question={Question} answer={Answer}",
                _options.Model, context.Start, context.End, context.Days.Count, finishReason,
                usage?.PromptTokens, usage?.CompletionTokens, reasoningTokens, sw.ElapsedMilliseconds,
                string.Join(",", citations), question.Trim(), answer);
            logger.LogDebug("[Assistant] Prompt context sent to OpenRouter:\n{PromptContext}", userPrompt);
        }
        else
        {
            logger.LogInformation("OpenRouter answered using {PromptTokens}/{CompletionTokens} tokens (reasoning={ReasoningTokens}) in {ElapsedMs}ms",
                usage?.PromptTokens, usage?.CompletionTokens, reasoningTokens, sw.ElapsedMilliseconds);
        }

        return new AssistantAnswerResult(answer, citations, ReadCitationDetails(metadata, citations, context.ProductionClimateUnavailable));
    }

    private static List<AssistantCitation> ReadCitationDetails(string? metadata, List<string> citations, bool climateUnavailable)
    {
        var details = new List<AssistantCitation>();
        if (metadata is null) return details;

        try
        {
            using var json = JsonDocument.Parse(metadata);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return details;
            foreach (var date in citations)
            {
                if (!json.RootElement.TryGetProperty(date, out var values) || values.ValueKind != JsonValueKind.Array)
                    continue;

                var sections = values.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString()!)
                    .Where(section => section is "sleep" or "heartrate" or "stress" ||
                        !climateUnavailable && section is ("climate" or "weather"))
                    .Distinct(StringComparer.Ordinal).ToList();
                if (sections.Count > 0) details.Add(new AssistantCitation(date, sections));
            }
        }
        catch (JsonException)
        {
            // A missing or truncated footer should not discard the answer or date links.
        }

        return details;
    }

    private static string BuildUserPrompt(string question, DailySummaryContext context)
    {
        var sb = new StringBuilder();
        sb.AppendLine(context.RangeRollup);
        sb.AppendLine();
        sb.AppendLine("Daily Summaries:");
        if (context.Days.Count == 0)
        {
            sb.AppendLine("(No telemetry rows exist in this date range.)");
        }
        else
        {
            foreach (var day in context.Days)
                sb.AppendLine(day.Content);
        }

        sb.AppendLine();
        sb.Append("Question: ").Append(question.Trim());
        return sb.ToString();
    }

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")]
    private static partial Regex DateRegex();

    public sealed record AssistantAnswerResult(string Answer, IReadOnlyList<string> Citations, IReadOnlyList<AssistantCitation> CitationDetails);
    public sealed record AssistantCitation(string Date, IReadOnlyList<string> Sections);

    private sealed class OpenRouterRequest
    {
        [JsonPropertyName("model")] public required string Model { get; init; }
        [JsonPropertyName("max_tokens")] public required int MaxTokens { get; init; }
        [JsonPropertyName("reasoning")] public required OpenRouterReasoning Reasoning { get; init; }
        [JsonPropertyName("provider")] public required OpenRouterProvider Provider { get; init; }
        [JsonPropertyName("messages")] public required List<OpenRouterMessage> Messages { get; init; }
    }

    private sealed class OpenRouterReasoning
    {
        [JsonPropertyName("enabled")] public required bool Enabled { get; init; }
    }

    private sealed class OpenRouterProvider
    {
        [JsonPropertyName("data_collection")] public required string DataCollection { get; init; }
        [JsonPropertyName("zdr")] public required bool Zdr { get; init; }
    }

    private sealed record OpenRouterMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed class OpenRouterResponse
    {
        [JsonPropertyName("choices")] public List<OpenRouterChoice> Choices { get; init; } = [];
        [JsonPropertyName("usage")] public OpenRouterUsage? Usage { get; init; }
    }

    private sealed class OpenRouterUsage
    {
        [JsonPropertyName("prompt_tokens")] public int PromptTokens { get; init; }
        [JsonPropertyName("completion_tokens")] public int CompletionTokens { get; init; }
        [JsonPropertyName("completion_tokens_details")] public OpenRouterCompletionDetails? CompletionTokensDetails { get; init; }
    }

    private sealed class OpenRouterCompletionDetails
    {
        [JsonPropertyName("reasoning_tokens")] public int ReasoningTokens { get; init; }
    }

    private sealed class OpenRouterChoice
    {
        [JsonPropertyName("finish_reason")] public string? FinishReason { get; init; }
        [JsonPropertyName("message")] public OpenRouterChoiceMessage? Message { get; init; }
    }

    private sealed class OpenRouterChoiceMessage
    {
        [JsonPropertyName("content")] public string? Content { get; init; }
    }
}
