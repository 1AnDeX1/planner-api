using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Planner.Infrastructure.Trackers.Jira.TestSupport;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Planner.Infrastructure.Trackers.Jira.Tests.Support;

internal sealed record RecordedRequest(string Method, string Path, string Query, string? Body, IReadOnlyDictionary<string, string> Headers)
{
    public JsonObject BodyJson => JsonNode.Parse(Body!)!.AsObject();

    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

/// <summary>
/// A WireMock server whose routes are small functions: a test says what a path answers (a fixture, a status, a sequence of answers) and
/// afterwards looks at the requests that arrived. Anything not routed is a 404 with a body, so a request the test did not expect shows.
/// </summary>
internal sealed class StubJira : IDisposable
{
    private readonly WireMockServer _server;
    private readonly Dictionary<(string Method, string Path), Func<RecordedRequest, Task<WireMock.ResponseMessage>>> _routes = [];

    public StubJira()
    {
        _server = WireMockServer.Start();
        _server.Given(Request.Create().WithPath("/*").UsingAnyMethod())
            .RespondWith(Response.Create().WithCallback(async request =>
            {
                var recorded = new RecordedRequest(
                    request.Method.ToUpperInvariant(),
                    request.Path,
                    request.Url.Contains('?', StringComparison.Ordinal) ? request.Url[request.Url.IndexOf('?', StringComparison.Ordinal)..] : string.Empty,
                    request.Body,
                    (request.Headers ?? new Dictionary<string, WireMock.Types.WireMockList<string>>()).ToDictionary(pair => pair.Key, pair => string.Join(',', pair.Value), StringComparer.OrdinalIgnoreCase));
                Requests.Enqueue(recorded);

                return _routes.TryGetValue((recorded.Method, recorded.Path), out var route)
                    ? await route(recorded)
                    : JiraDatasetServer.Json(404, new JsonObject { ["errorMessages"] = new JsonArray("Not routed in the stub: " + recorded.Method + " " + recorded.Path) });
            }));
    }

    public string Url => _server.Url!;

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    public StubJira On(string method, string path, Func<RecordedRequest, WireMock.ResponseMessage> handler)
    {
        _routes[(method, path)] = request => Task.FromResult(handler(request));
        return this;
    }

    public StubJira OnAsync(string method, string path, Func<RecordedRequest, Task<WireMock.ResponseMessage>> handler)
    {
        _routes[(method, path)] = handler;
        return this;
    }

    public StubJira OnJson(string method, string path, int status, JsonNode body, params (string Name, string Value)[] headers)
        => On(method, path, _ => JiraDatasetServer.Json(status, body, headers));

    /// <summary>Answers with the given responses one after another (the last one repeats).</summary>
    public StubJira OnSequence(string method, string path, params Func<WireMock.ResponseMessage>[] responses)
    {
        var next = 0;
        return On(method, path, _ => responses[Math.Min(Interlocked.Increment(ref next) - 1, responses.Length - 1)]());
    }

    public StubJira OnText(string method, string path, int status, string body, string contentType = "text/html")
        => On(method, path, _ =>
        {
            var message = new WireMock.ResponseMessage
            {
                StatusCode = status,
                BodyData = new WireMock.Util.BodyData { DetectedBodyType = WireMock.Types.BodyType.String, BodyAsString = body },
            };
            message.AddHeader("Content-Type", contentType);
            return message;
        });

    public int Count(string method, string path) => Requests.Count(request => request.Method == method && request.Path == path);

    public void Dispose() => _server.Dispose();
}
