using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Polly.Timeout;

namespace Planner.Infrastructure.Trackers.Jira.Http;

/// <summary>
/// The only place that talks HTTP to Jira (plan 08, 8.2): builds the request for a connection, authenticates it, maps what comes back to a
/// <see cref="Result{T}"/> and logs <b>only</b> the method, the path without its query, the status, the duration and the rate-limit
/// headers. Never a secret, a body, a text of an issue or the query of a search (it may be a person's name). The retries, the timeout of an
/// attempt and the limit of concurrent requests are in the handler chain of the named client (see the registration).
/// </summary>
internal sealed partial class JiraHttpClient
{
    public const string ClientName = "planner-jira";

    private static readonly string UserAgent = $"Planner/{typeof(JiraHttpClient).Assembly.GetName().Version?.ToString(3) ?? "0"}";

    private static readonly JsonSerializerOptions Json = CreateJsonOptions();

    private readonly IHttpClientFactory _clients;
    private readonly IJiraAuthProvider _auth;
    private readonly ILogger<JiraHttpClient> _logger;
    private readonly TimeProvider _time;

    public JiraHttpClient(
        IHttpClientFactory clients,
        IJiraAuthProvider auth,
        ILogger<JiraHttpClient> logger,
        TimeProvider time)
    {
        _clients = clients;
        _auth = auth;
        _logger = logger;
        _time = time;
    }

    /// <param name="authenticated"><c>false</c> for the few public endpoints: the credentials then do not leave the server at all.</param>
    public Task<Result<T>> GetAsync<T>(ConnectionInfo connection, string pathAndQuery, bool authenticated, CancellationToken ct)
        where T : class
        => SendAsync<T>(connection, HttpMethod.Get, pathAndQuery, body: null, authenticated, ct);

    public Task<Result<T>> PostAsync<T>(ConnectionInfo connection, string path, object body, CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(body);
        return SendAsync<T>(connection, HttpMethod.Post, path, body, authenticated: true, ct);
    }

    private async Task<Result<T>> SendAsync<T>(
        ConnectionInfo connection,
        HttpMethod method,
        string pathAndQuery,
        object? body,
        bool authenticated,
        CancellationToken ct)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(connection);
        ct.ThrowIfCancellationRequested();

        if (!Uri.TryCreate(connection.BaseUrl.TrimEnd('/') + pathAndQuery, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            return TrackerErrors.Unavailable();
        }

        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd(UserAgent);

        if (authenticated)
        {
            if (_auth.CreateHeader(connection) is not { } header)
            {
                // A Jira connection without an e-mail and a token cannot work: the same answer as when Jira rejects it.
                return TrackerErrors.CredentialsRejected();
            }

            request.Headers.Authorization = header;
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), mediaType: null, Json);
        }

        var path = uri.AbsolutePath;
        var started = _time.GetTimestamp();

        HttpResponseMessage response;
        try
        {
            using var client = _clients.CreateClient(ClientName);
            response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or OperationCanceledException or IOException)
        {
            var failedAfter = (long)_time.GetElapsedTime(started).TotalMilliseconds;
            var errorType = ex.GetType().Name;
            LogFailed(_logger, method.Method, path, errorType, failedAfter);
            return TrackerErrors.Unavailable();
        }

        using (response)
        {
            var elapsed = (long)_time.GetElapsedTime(started).TotalMilliseconds;
            var status = (int)response.StatusCode;
            var rateLimit = _logger.IsEnabled(LogLevel.Debug) ? RateLimitInfo(response) : string.Empty;
            LogResponse(_logger, method.Method, path, status, elapsed, rateLimit);

            if (!response.IsSuccessStatusCode)
            {
                return JiraErrorMapper.Map(response.StatusCode, response.Headers);
            }

            try
            {
                var value = await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false);
                if (value is null)
                {
                    return TrackerErrors.BadResponse();
                }

                return value;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // Not JSON (a login page with status 200, for instance), or JSON of another shape. The body stays out of the log.
                return TrackerErrors.BadResponse();
            }
        }
    }

    /// <summary>The headers that tell how close the client is to the limit; their values are numbers and reasons, nothing personal.</summary>
    private static string RateLimitInfo(HttpResponseMessage response)
    {
        var parts = response.Headers
            .Where(header => header.Key.StartsWith("X-RateLimit", StringComparison.OrdinalIgnoreCase)
                             || header.Key.Equals("RateLimit-Reason", StringComparison.OrdinalIgnoreCase)
                             || header.Key.Equals("Retry-After", StringComparison.OrdinalIgnoreCase))
            .Select(header => $"{header.Key}={string.Join(',', header.Value)}");
        return string.Join(' ', parts);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,

            // ADF documents nest deeper than the default limit of 64 now and then.
            MaxDepth = 256,
        };
        options.Converters.Add(new LenientStringConverter());
        return options;
    }

    [LoggerMessage(EventId = 4001, Level = LogLevel.Debug, Message = "Jira {Method} {Path} -> {Status} in {ElapsedMs} ms {RateLimit}")]
    private static partial void LogResponse(ILogger logger, string method, string path, int status, long elapsedMs, string rateLimit);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Warning, Message = "Jira {Method} {Path} failed ({Error}) after {ElapsedMs} ms")]
    private static partial void LogFailed(ILogger logger, string method, string path, string error, long elapsedMs);

    /// <summary>Jira sends ids as texts, but an id as a number must not break the reading.</summary>
    private sealed class LenientStringConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString(),
                JsonTokenType.Number => System.Text.Encoding.UTF8.GetString(reader.ValueSpan),
                JsonTokenType.Null => null,
                _ => throw new JsonException("A text was expected."),
            };

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }
}
