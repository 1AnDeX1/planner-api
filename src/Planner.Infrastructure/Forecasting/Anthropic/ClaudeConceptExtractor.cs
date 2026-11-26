using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;

namespace Planner.Infrastructure.Forecasting.Anthropic;

/// <summary>
/// Extracts the concepts of tasks with the Messages API of Anthropic (plan 14, stage C): one <c>POST /v1/messages</c> with <c>temperature: 0</c>, the
/// tasks as a JSON array in the user message, a JSON array of <c>{"id", "concepts"}</c> in the answer. Plain <see cref="HttpClient"/>, no SDK. Retries
/// a 429, a 5xx, a network error and a timeout with an exponential pause (on the injected <see cref="TimeProvider"/>), and never throws for a failure
/// of the service: the caller gets the failure and falls back to the words.
/// <para>
/// <b>Privacy.</b> The title and the description of a task leave the system through this class and nowhere else. It never logs them, the answer, the
/// headers or the key: only the status code and the attempt number.
/// </para>
/// </summary>
public sealed partial class ClaudeConceptExtractor : ITextConceptExtractor
{
    /// <summary>The version of the prompt and of the normalization (the stored version of the concepts is this and the model; another one extracts again).</summary>
    public const string PromptVersion = "concepts-1";

    public const string AnthropicVersion = "2023-06-01";

    /// <summary>The longest description sent; the rest says little more about the topic and costs money.</summary>
    public const int MaxDescriptionLength = 1500;

    private const int MaxOutputTokens = 4096;
    private const string MessagesPath = "v1/messages";
    private static readonly TimeSpan RetryBaseDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryAfterLimit = TimeSpan.FromSeconds(30);

    private const string SystemPrompt =
        "For each task return a JSON array of objects {\"id\", \"concepts\"}, where \"concepts\" is up to 8 normalized concepts in English: "
        + "lower case, singular, 1-2 words each, without noise words and without people's names; the concepts reflect the subject area and the action "
        + "(for example: authentication, payment, excel export, validation). Nothing but the JSON.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly HttpClient _http;
    private readonly IOptions<AnthropicOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ClaudeConceptExtractor> _logger;

    public ClaudeConceptExtractor(HttpClient http, IOptions<AnthropicOptions> options, TimeProvider time, ILogger<ClaudeConceptExtractor> logger)
    {
        _http = http;
        _options = options;
        _time = time;
        _logger = logger;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.Value.ApiKey);

    public string Version => $"{PromptVersion}/{_options.Value.Model}";

    public async Task<ConceptExtraction> ExtractAsync(IReadOnlyList<ConceptSource> tasks, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        var options = _options.Value;
        if (!IsConfigured)
        {
            return ConceptExtraction.Failed(ConceptFailure.NoKey);
        }

        if (tasks.Count == 0)
        {
            return new ConceptExtraction(new Dictionary<string, IReadOnlyList<string>>(), null);
        }

        var body = BuildBody(options, tasks);

        for (var attempt = 0; attempt <= options.MaxRetries; attempt++)
        {
            var (response, retryAfter) = await TrySendAsync(options, body, attempt, ct);
            if (response is not null)
            {
                return response;
            }

            if (attempt < options.MaxRetries)
            {
                var pause = retryAfter ?? TimeSpan.FromTicks(RetryBaseDelay.Ticks << attempt);
                await Task.Delay(pause, _time, ct);
            }
        }

        LogGaveUp(_logger, options.MaxRetries + 1);
        return ConceptExtraction.Failed(ConceptFailure.Unavailable);
    }

    // Null means "try again" (the pause the service asked for comes with it); anything else is the final answer.
    private async Task<(ConceptExtraction? Answer, TimeSpan? RetryAfter)> TrySendAsync(AnthropicOptions options, string body, int attempt, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.TimeoutSeconds), _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, MessagesPath)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("x-api-key", options.ApiKey);
            request.Headers.Add("anthropic-version", AnthropicVersion);

            using var response = await _http.SendAsync(request, linked.Token);
            var status = (int)response.StatusCode;
            LogResponded(_logger, status, attempt + 1);

            if (response.StatusCode == HttpStatusCode.TooManyRequests || status >= 500)
            {
                return (null, RetryAfterOf(response));
            }

            if (!response.IsSuccessStatusCode)
            {
                // A refusal (a bad key, a bad request) does not get better by asking again.
                return (ConceptExtraction.Failed(ConceptFailure.Unavailable), null);
            }

            var text = ReadText(await response.Content.ReadAsStringAsync(linked.Token));
            var parsed = ConceptResponseParser.Parse(text);
            return parsed is null || parsed.Count == 0
                ? (ConceptExtraction.Failed(ConceptFailure.InvalidResponse), null)
                : (new ConceptExtraction(parsed, null), null);
        }
        catch (HttpRequestException)
        {
            LogNetworkError(_logger, attempt + 1);
            return (null, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LogTimedOut(_logger, attempt + 1);
            return (null, null);
        }
        catch (JsonException)
        {
            return (ConceptExtraction.Failed(ConceptFailure.InvalidResponse), null);
        }
    }

    private static string BuildBody(AnthropicOptions options, IReadOnlyList<ConceptSource> tasks)
    {
        var items = tasks.Select(task => new
        {
            id = task.Id,
            title = task.Title,
            description = Truncate(task.Description),
        });

        return JsonSerializer.Serialize(
            new
            {
                model = options.Model,
                max_tokens = MaxOutputTokens,
                temperature = 0,
                system = SystemPrompt,
                messages = new[] { new { role = "user", content = JsonSerializer.Serialize(items, Json) } },
            },
            Json);
    }

    private static string? Truncate(string? description)
        => description is { Length: > MaxDescriptionLength } ? description[..MaxDescriptionLength] : description;

    // The text blocks of the answer, joined: {"content": [{"type": "text", "text": "..."}], ...}.
    private static string ReadText(string responseBody)
    {
        using var document = JsonDocument.Parse(responseBody);
        if (!document.RootElement.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var block in content.EnumerateArray())
        {
            if (block.TryGetProperty("type", out var type) && type.GetString() == "text" && block.TryGetProperty("text", out var text))
            {
                builder.Append(text.GetString());
            }
        }

        return builder.ToString();
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var after = response.Headers.RetryAfter?.Delta;
        return after is { } delta && delta > TimeSpan.Zero ? (delta < RetryAfterLimit ? delta : RetryAfterLimit) : null;
    }

    [LoggerMessage(EventId = 340, Level = LogLevel.Debug, Message = "The concept service answered {StatusCode} (attempt {Attempt})")]
    private static partial void LogResponded(ILogger logger, int statusCode, int attempt);

    [LoggerMessage(EventId = 341, Level = LogLevel.Warning, Message = "The concept service could not be reached (attempt {Attempt})")]
    private static partial void LogNetworkError(ILogger logger, int attempt);

    [LoggerMessage(EventId = 342, Level = LogLevel.Warning, Message = "The concept service did not answer in time (attempt {Attempt})")]
    private static partial void LogTimedOut(ILogger logger, int attempt);

    [LoggerMessage(EventId = 343, Level = LogLevel.Warning, Message = "The concept service is unavailable after {Attempts} attempts")]
    private static partial void LogGaveUp(ILogger logger, int attempts);
}
