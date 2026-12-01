using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Planner.Application.Abstractions.Forecasting;
using Planner.Infrastructure.Forecasting.Anthropic;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Planner.Infrastructure.IntegrationTests.Anthropic;

/// <summary>
/// The client of the Messages API against an imitation of it (WireMock.Net): the request it makes, the answers it reads, the repeats on 429 and
/// 5xx with a growing pause on a clock the test moves, the timeout, and that the key and the text of a task never get into a log. The real
/// service is never reached.
/// <para>
/// <b>Nothing here depends on how fast the machine is.</b> The clock of the test stands still while a request is under way; it is moved only when
/// the client is known to wait on it (see <see cref="RunAsync"/>): over a pause, after the service has answered, or over the time limit of a
/// request, when the test knows that no answer will come.
/// </para>
/// </summary>
public sealed class ClaudeConceptExtractorTests : IDisposable
{
    // Not a real key: a recognizable one, so that a test can look for it in logs and bodies.
    private const string Key = "sk-ant-test-0123456789-NOT-A-REAL-KEY";

    private readonly WireMockServer _server = WireMockServer.Start();

    // What happens during a call, in the order it happens: the client starts to wait on the clock; the service answers; the service will not answer.
    private readonly Channel<CallEvent> _events = Channel.CreateUnbounded<CallEvent>();
    private readonly SignallingTimeProvider _time;
    private readonly CapturingLogger<ClaudeConceptExtractor> _logger = new();

    /// <summary>The pauses between the attempts of the call run by <see cref="RunAsync"/>.</summary>
    private readonly List<TimeSpan> _pauses = [];

    public ClaudeConceptExtractorTests()
    {
        _time = new SignallingTimeProvider(_events.Writer);
    }

    public void Dispose()
    {
        _server.Dispose();
        GC.SuppressFinalize(this);
    }

    private ClaudeConceptExtractor Extractor(Action<AnthropicOptions>? configure = null, HttpMessageHandler? handler = null)
    {
        var options = new AnthropicOptions { ApiKey = Key, BaseUrl = _server.Url! };
        configure?.Invoke(options);
        var http = new HttpClient(handler ?? new SignallingHandler(_events.Writer));
        http.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        http.Timeout = Timeout.InfiniteTimeSpan;
        return new ClaudeConceptExtractor(http, Options.Create(options), _time, _logger);
    }

    private static string Message(string text)
        => JsonSerializer.Serialize(new { id = "msg_1", type = "message", role = "assistant", content = new[] { new { type = "text", text } }, stop_reason = "end_turn" });

    private void Answer(int status, string body)
        => _server.Given(Request.Create().WithPath("/v1/messages").UsingPost())
            .RespondWith(Response.Create().WithStatusCode(status).WithHeader("content-type", "application/json").WithBody(body));

    private static List<ConceptSource> Tasks(params string[] titles)
        => [.. titles.Select((title, index) => new ConceptSource((index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), title, "A private description of " + title))];

    /// <summary>
    /// Runs the call to its end, moving the clock only when that is what the client waits for. An attempt starts a timer (its time limit) and sends
    /// the request. Once the attempt is over (the service answered, or the test let its time limit pass), the next timer the client starts is the
    /// pause before the next attempt: the clock is moved over exactly that pause. A call that needs no further attempt simply ends.
    /// </summary>
    private async Task<ConceptExtraction> RunAsync(ClaudeConceptExtractor extractor, IReadOnlyList<ConceptSource> tasks)
    {
        var ct = TestContext.Current.CancellationToken;
        var call = extractor.ExtractAsync(tasks, ct);
        var attemptIsOver = false;
        var timeLimit = TimeSpan.Zero;
        while (true)
        {
            var next = _events.Reader.ReadAsync(ct).AsTask();
            if (await Task.WhenAny(call, next) == call)
            {
                return await call;
            }

            switch (await next)
            {
                case TimerStarted pause when attemptIsOver:
                    attemptIsOver = false;
                    _pauses.Add(pause.Due);
                    _time.Advance(pause.Due);
                    break;
                case TimerStarted limit:
                    timeLimit = limit.Due;
                    break;
                case ServiceAnswered:
                    attemptIsOver = true;
                    break;
                case ServiceWillNotAnswer:
                    attemptIsOver = true;
                    _time.Advance(timeLimit);
                    break;
            }
        }
    }

    private static TimeSpan[] Seconds(params int[] seconds) => [.. seconds.Select(second => TimeSpan.FromSeconds(second))];

    // ---- the request

    [Fact]
    public async Task Request_IsAPostToTheMessagesApi_WithTheKeyTheVersionAndTheDocumentedBody()
    {
        Answer(200, Message("""[{"id": "1", "concepts": ["export"]}]"""));

        var result = await RunAsync(Extractor(o => o.Model = "claude-test-model"), Tasks("Export reports"));

        result.Failure.ShouldBeNull();
        var request = _server.LogEntries.Single().RequestMessage!;
        request.Path.ShouldBe("/v1/messages");
        request.Method.ShouldBe("POST");
        request.Headers!.Single(header => string.Equals(header.Key, "x-api-key", StringComparison.OrdinalIgnoreCase)).Value.ShouldBe([Key]);
        request.Headers!.Single(header => string.Equals(header.Key, "anthropic-version", StringComparison.OrdinalIgnoreCase)).Value.ShouldBe(["2023-06-01"]);
        request.Headers!.Single(header => string.Equals(header.Key, "content-type", StringComparison.OrdinalIgnoreCase)).Value.Single().ShouldStartWith("application/json");

        using var body = JsonDocument.Parse(request.Body!);
        var root = body.RootElement;
        root.GetProperty("model").GetString().ShouldBe("claude-test-model");
        root.GetProperty("max_tokens").GetInt32().ShouldBeGreaterThan(0);
        root.GetProperty("temperature").GetInt32().ShouldBe(0);
        root.GetProperty("system").GetString()!.ShouldContain("JSON array");
        root.GetProperty("system").GetString()!.ShouldContain("up to 8");
        var message = root.GetProperty("messages").EnumerateArray().Single();
        message.GetProperty("role").GetString().ShouldBe("user");

        // The user message is the array of the tasks: {id, title, description}.
        using var tasks = JsonDocument.Parse(message.GetProperty("content").GetString()!);
        var task = tasks.RootElement.EnumerateArray().Single();
        task.GetProperty("id").GetString().ShouldBe("1");
        task.GetProperty("title").GetString().ShouldBe("Export reports");
        task.GetProperty("description").GetString().ShouldBe("A private description of Export reports");
    }

    [Fact]
    public async Task Request_ADescriptionIsCutAtFifteenHundredCharacters()
    {
        Answer(200, Message("""[{"id": "1", "concepts": ["export"]}]"""));
        var tasks = new List<ConceptSource> { new("1", "Title", new string('x', 5000)) };

        await RunAsync(Extractor(), tasks);

        using var body = JsonDocument.Parse(_server.LogEntries.Single().RequestMessage!.Body!);
        using var sent = JsonDocument.Parse(body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!);
        sent.RootElement[0].GetProperty("description").GetString()!.Length.ShouldBe(1500);
    }

    [Fact]
    public async Task Request_ABatchIsOneRequest()
    {
        Answer(200, Message("""[{"id": "1", "concepts": ["a"]}, {"id": "2", "concepts": ["b"]}, {"id": "3", "concepts": ["c"]}]"""));

        var result = await RunAsync(Extractor(), Tasks("One", "Two", "Three"));

        _server.LogEntries.Count.ShouldBe(1);
        result.Concepts.Keys.OrderBy(k => k, StringComparer.Ordinal).ShouldBe(["1", "2", "3"]);
    }

    [Fact]
    public async Task NoTasks_AreNoRequest()
    {
        var result = await RunAsync(Extractor(), []);

        result.Concepts.ShouldBeEmpty();
        result.Failure.ShouldBeNull();
        _server.LogEntries.ShouldBeEmpty();
    }

    // ---- the answer

    [Fact]
    public async Task Answer_IsParsedAndNormalized()
    {
        Answer(200, Message("```json\n[{\"id\": \"1\", \"concepts\": [\"  Excel Export\", \"Payment!\", \"excel export\"]}]\n```"));

        var result = await RunAsync(Extractor(), Tasks("Export"));

        result.Failure.ShouldBeNull();
        result.Concepts["1"].ShouldBe(["excel export", "payment"]);
    }

    [Theory]
    [InlineData("I could not do that.")]
    [InlineData("[]")]
    [InlineData("[1, 2, 3]")]
    public async Task Answer_WithoutUsableJson_IsAnInvalidResponse_AndIsNotRepeated(string text)
    {
        Answer(200, Message(text));

        var result = await RunAsync(Extractor(), Tasks("Export"));

        result.Failure.ShouldBe(ConceptFailure.InvalidResponse);
        _server.LogEntries.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Answer_ThatIsNotAMessage_IsAnInvalidResponse()
    {
        Answer(200, "<html>a proxy page</html>");

        (await RunAsync(Extractor(), Tasks("Export"))).Failure.ShouldBe(ConceptFailure.InvalidResponse);
    }

    // ---- failures and repeats

    [Theory]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(529)]
    public async Task Retryable_Status_IsRepeatedWithAnExponentialPause_ThenGivesUp(int status)
    {
        Answer(status, """{"type": "error"}""");
        var started = _time.GetUtcNow();

        var result = await RunAsync(Extractor(), Tasks("Export"));

        result.Failure.ShouldBe(ConceptFailure.Unavailable);
        _server.LogEntries.Count.ShouldBe(4, "one attempt and three repeats");

        // The pauses are 1, 2 and 4 seconds on the clock of the test, and nothing else moved it.
        _pauses.ShouldBe(Seconds(1, 2, 4));
        (_time.GetUtcNow() - started).ShouldBe(TimeSpan.FromSeconds(7));
    }

    [Fact]
    public async Task Retryable_Status_ThatThenRecovers_IsAnAnswer()
    {
        _server.Given(Request.Create().WithPath("/v1/messages").UsingPost()).InScenario("flaky").WillSetStateTo("second")
            .RespondWith(Response.Create().WithStatusCode(429));
        _server.Given(Request.Create().WithPath("/v1/messages").UsingPost()).InScenario("flaky").WhenStateIs("second").WillSetStateTo("third")
            .RespondWith(Response.Create().WithStatusCode(503));
        _server.Given(Request.Create().WithPath("/v1/messages").UsingPost()).InScenario("flaky").WhenStateIs("third")
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(Message("""[{"id": "1", "concepts": ["export"]}]""")));

        var result = await RunAsync(Extractor(), Tasks("Export"));

        result.Failure.ShouldBeNull();
        result.Concepts["1"].ShouldBe(["export"]);
        _server.LogEntries.Count.ShouldBe(3);
        _pauses.ShouldBe(Seconds(1, 2));
    }

    [Fact]
    public async Task Retries_FollowTheOption()
    {
        Answer(503, "{}");

        await RunAsync(Extractor(o => o.MaxRetries = 1), Tasks("Export"));

        _server.LogEntries.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    public async Task Refusal_IsNotRepeated(int status)
    {
        Answer(status, """{"type": "error", "error": {"type": "authentication_error"}}""");

        var result = await RunAsync(Extractor(), Tasks("Export"));

        result.Failure.ShouldBe(ConceptFailure.Unavailable);
        _server.LogEntries.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ARequestThatDoesNotAnswer_TimesOutOnTheClock_AndIsRepeated()
    {
        var handler = new HangingHandler(_events.Writer);
        var started = _time.GetUtcNow();

        var result = await RunAsync(Extractor(o => o.TimeoutSeconds = 20, handler), Tasks("Export"));

        result.Failure.ShouldBe(ConceptFailure.Unavailable);
        handler.Calls.ShouldBe(4);
        _pauses.ShouldBe(Seconds(1, 2, 4));
        (_time.GetUtcNow() - started).ShouldBe(TimeSpan.FromSeconds((4 * 20) + 7), "four time limits and three pauses");
    }

    [Fact]
    public async Task ANetworkError_IsRepeated_ThenGivesUp()
    {
        var handler = new ThrowingHandler(_events.Writer);

        var result = await RunAsync(Extractor(handler: handler), Tasks("Export"));

        result.Failure.ShouldBe(ConceptFailure.Unavailable);
        handler.Calls.ShouldBe(4);
        _pauses.ShouldBe(Seconds(1, 2, 4));
    }

    [Fact]
    public async Task CancellingTheCall_StopsItAtOnce_NotAsAFailureToBeRepeated()
    {
        using var cts = new CancellationTokenSource();
        var handler = new HangingHandler(_events.Writer);
        var call = Extractor(handler: handler).ExtractAsync(Tasks("Export"), cts.Token);

        // The request is under way: the client has started its time limit and the service has the request.
        (await _events.Reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<TimerStarted>();
        (await _events.Reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeOfType<ServiceWillNotAnswer>();

        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => call);
        handler.Calls.ShouldBe(1);
    }

    // ---- the key

    [Fact]
    public async Task WithoutAKey_NothingIsSent_AndTheModeIsNotAvailable()
    {
        var extractor = Extractor(o => o.ApiKey = null);

        extractor.IsConfigured.ShouldBeFalse();
        var result = await RunAsync(extractor, Tasks("Export"));

        result.Failure.ShouldBe(ConceptFailure.NoKey);
        _server.LogEntries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankKey_IsNoKey(string key)
        => Extractor(o => o.ApiKey = key).IsConfigured.ShouldBeFalse();

    [Fact]
    public void TheVersion_IsThePromptVersionAndThePinnedModel()
        => Extractor().Version.ShouldBe("concepts-1/claude-haiku-4-5-20251001");

    [Theory]
    [InlineData(200)]
    [InlineData(429)]
    [InlineData(401)]
    public async Task NeitherTheKeyNorTheTextOfATask_EverReachesALog(int status)
    {
        Answer(status, status == 200 ? Message("""[{"id": "1", "concepts": ["export"]}]""") : """{"type": "error", "message": "bad key"}""");

        await RunAsync(Extractor(), Tasks("A very secret title"));

        _logger.Messages.ShouldNotBeEmpty("something was logged");
        _logger.Messages.ShouldAllBe(message => !message.Contains(Key, StringComparison.Ordinal), "the key is never logged");
        _logger.Messages.ShouldAllBe(message => !message.Contains("secret", StringComparison.OrdinalIgnoreCase), "the text of a task is never logged");
        _logger.Messages.ShouldAllBe(message => !message.Contains("private description", StringComparison.OrdinalIgnoreCase));
        _logger.Messages.ShouldAllBe(message => !message.Contains("concepts", StringComparison.OrdinalIgnoreCase), "the answer is never logged");
    }

    [Fact]
    public void TheResult_HasNoPlaceForTheKey()
        => JsonSerializer.Serialize(new ConceptExtraction(new Dictionary<string, IReadOnlyList<string>> { ["1"] = ["export"] }, null)).ShouldNotContain(Key);

    // ---- helpers

    private abstract record CallEvent;

    /// <summary>The client started a timer on the clock of the test: the time limit of a request, or a pause between attempts.</summary>
    private sealed record TimerStarted(TimeSpan Due) : CallEvent;

    /// <summary>The service answered the request (an answer of any status, or a network error).</summary>
    private sealed record ServiceAnswered : CallEvent;

    /// <summary>The service has the request and will never answer it.</summary>
    private sealed record ServiceWillNotAnswer : CallEvent;

    /// <summary>The clock of the test, which says when somebody starts to wait on it.</summary>
    private sealed class SignallingTimeProvider : FakeTimeProvider
    {
        private readonly ChannelWriter<CallEvent> _events;

        public SignallingTimeProvider(ChannelWriter<CallEvent> events)
        {
            _events = events;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);

            // After the timer exists: a clock moved from now on reaches it.
            _events.TryWrite(new TimerStarted(dueTime));
            return timer;
        }
    }

    /// <summary>The real transport to the imitated service; says when the answer is there.</summary>
    private sealed class SignallingHandler : DelegatingHandler
    {
        private readonly ChannelWriter<CallEvent> _events;

        public SignallingHandler(ChannelWriter<CallEvent> events)
            : base(new HttpClientHandler())
        {
            _events = events;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            _events.TryWrite(new ServiceAnswered());
            return response;
        }
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        private readonly ChannelWriter<CallEvent> _events;

        public HangingHandler(ChannelWriter<CallEvent> events)
        {
            _events = events;
        }

        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            _events.TryWrite(new ServiceWillNotAnswer());
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly ChannelWriter<CallEvent> _events;

        public ThrowingHandler(ChannelWriter<CallEvent> events)
        {
            _events = events;
        }

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            _events.TryWrite(new ServiceAnswered());
            throw new HttpRequestException("connection refused");
        }
    }

    /// <summary>Keeps everything written to it, at every level, as the text a log would show.</summary>
    internal sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_messages)
                {
                    return [.. _messages];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception) + " " + exception;
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            {
                text += " " + string.Join(' ', pairs.Select(pair => $"{pair.Key}={pair.Value}"));
            }

            lock (_messages)
            {
                _messages.Add(text);
            }
        }
    }
}
