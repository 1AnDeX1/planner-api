using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Planner.JiraSeed;

/// <summary>
/// The one gate every writing request passes before it is sent. Allowed are only the four <c>POST</c>s of the seed, only into the project of
/// <c>JIRA_PROJECT</c>, and a worklog or a transition only of an issue this tool created (in this run, or marked by an earlier one). So an
/// issue the author already had can not be changed, whatever the rest of the code does. There is no <c>PUT</c> and no <c>DELETE</c>.
/// </summary>
internal sealed class WriteGuard
{
    private readonly string _projectKey;
    private readonly HashSet<string> _ownIssues = new(StringComparer.Ordinal);

    public WriteGuard(string projectKey, bool allowWrites)
    {
        _projectKey = projectKey;
        AllowsWrites = allowWrites;
    }

    public bool AllowsWrites { get; }

    public void Own(string issueKey)
    {
        if (!issueKey.StartsWith(_projectKey + "-", StringComparison.Ordinal))
        {
            throw new SeedException($"Задача {issueKey} не з проєкту {_projectKey}.");
        }

        _ownIssues.Add(issueKey);
    }

    public void Check(HttpMethod method, string pathAndQuery, JsonObject body)
    {
        var path = pathAndQuery.Split('?')[0];
        var allowed = AllowsWrites && method == HttpMethod.Post && (
            (path == JiraRequests.ComponentPath && (string?)body["project"] == _projectKey)
            || (path == JiraRequests.IssuePath && (string?)body["fields"]?["project"]?["key"] == _projectKey)
            || _ownIssues.Any(key => path == JiraRequests.WorklogPath(key) || path == JiraRequests.TransitionsPath(key)));

        if (!allowed)
        {
            throw new SeedException($"Заборонений запит на запис: {method} {path}. Нічого не надіслано.");
        }
    }
}

/// <summary>What Jira answered: the status and, when the body is JSON, its root.</summary>
internal sealed record JiraAnswer(HttpStatusCode Status, JsonElement Body)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;
}

/// <summary>
/// A small client of the REST API. Nothing is logged. A read is repeated after <c>429</c>, a gateway failure or a lost connection; a write
/// only after <c>429</c> (the request was refused), because after anything else it may have been carried out.
/// </summary>
internal sealed class JiraClient
{
    private const int Attempts = 5;
    private static readonly TimeSpan MaxPause = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly SeedSettings _settings;
    private readonly WriteGuard _guard;
    private readonly Func<TimeSpan, CancellationToken, Task> _pause;

    public JiraClient(HttpClient http, SeedSettings settings, WriteGuard guard, Func<TimeSpan, CancellationToken, Task>? pause = null)
    {
        _http = http;
        _settings = settings;
        _guard = guard;
        _pause = pause ?? Task.Delay;
    }

    public WriteGuard Guard => _guard;

    /// <summary>A <c>GET</c> whose caller looks at the status itself.</summary>
    public Task<JiraAnswer> TryGetAsync(string pathAndQuery, CancellationToken ct) => SendAsync(HttpMethod.Get, pathAndQuery, null, ct);

    /// <summary>A <c>GET</c> that has to succeed.</summary>
    public async Task<JsonElement> GetAsync(string pathAndQuery, CancellationToken ct)
        => Require(HttpMethod.Get, pathAndQuery, await TryGetAsync(pathAndQuery, ct).ConfigureAwait(false));

    /// <summary>A <c>POST</c> that has to succeed. It passes <see cref="WriteGuard"/> first.</summary>
    public async Task<JsonElement> PostAsync(string pathAndQuery, JsonObject body, CancellationToken ct)
    {
        _guard.Check(HttpMethod.Post, pathAndQuery, body);
        return Require(HttpMethod.Post, pathAndQuery, await SendAsync(HttpMethod.Post, pathAndQuery, body, ct).ConfigureAwait(false));
    }

    /// <summary>The messages of a refusal, cleaned; empty when Jira gave none.</summary>
    public string Messages(JsonElement body)
    {
        var messages = new List<string>();
        if (body.ValueKind == JsonValueKind.Object)
        {
            if (body.TryGetProperty("errorMessages", out var general) && general.ValueKind == JsonValueKind.Array)
            {
                messages.AddRange(general.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.String).Select(m => m.GetString()!));
            }

            if (body.TryGetProperty("errors", out var byField) && byField.ValueKind == JsonValueKind.Object)
            {
                messages.AddRange(byField.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.String)
                    .Select(p => $"{p.Name}: {p.Value.GetString()}"));
            }
        }

        var text = _settings.Redact(string.Join("; ", messages)).ReplaceLineEndings(" ");
        return text.Length <= 500 ? text : text[..500];
    }

    private JsonElement Require(HttpMethod method, string pathAndQuery, JiraAnswer answer)
    {
        if (answer.IsSuccess)
        {
            return answer.Body;
        }

        var path = pathAndQuery.Split('?')[0];
        throw new SeedException($"Jira відповіла {(int)answer.Status} на {method} {path}. {Messages(answer.Body)}".TrimEnd());
    }

    private async Task<JiraAnswer> SendAsync(HttpMethod method, string pathAndQuery, JsonObject? body, CancellationToken ct)
    {
        var read = method == HttpMethod.Get;
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, new Uri(_settings.BaseUri, pathAndQuery));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _settings.AuthorizationParameter);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body is not null)
            {
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            }

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                if (read && attempt < Attempts)
                {
                    await _pause(Backoff(attempt), ct).ConfigureAwait(false);
                    continue;
                }

                var unknown = read ? string.Empty : " Запит на запис міг виконатися: повторний запуск перевірить це за позначками задач.";
                throw new SeedException($"Немає відповіді від Jira ({exception.GetType().Name}).{unknown}", exception);
            }

            using (response)
            {
                var retry = response.StatusCode == HttpStatusCode.TooManyRequests
                            || (read && response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout);
                if (retry && attempt < Attempts)
                {
                    var wanted = response.Headers.RetryAfter?.Delta ?? Backoff(attempt);
                    await _pause(wanted > MaxPause ? MaxPause : wanted, ct).ConfigureAwait(false);
                    continue;
                }

                var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return new JiraAnswer(response.StatusCode, Parse(text));
            }
        }
    }

    private static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));

    private static JsonElement Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return default;
        }
    }
}

/// <summary>Reading JSON without exceptions for what is missing.</summary>
internal static class Json
{
    public static JsonElement? Property(this JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    public static string? Text(this JsonElement element, string name)
        => element.Property(name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    public static bool? Flag(this JsonElement element, string name)
        => element.Property(name) is { ValueKind: JsonValueKind.True or JsonValueKind.False } value ? value.GetBoolean() : null;

    public static IEnumerable<JsonElement> Items(this JsonElement element, string name)
        => element.Property(name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];
}
