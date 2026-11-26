using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Jira;

namespace Planner.Infrastructure.Trackers.Jira.Tests.Support;

/// <summary>Loads the hand-written fixtures (<c>fixtures/jira/*.json</c>; the <c>_note</c> property says where the format comes from).</summary>
internal static class Fixtures
{
    public static string Directory { get; } = Path.Combine(AppContext.BaseDirectory, "fixtures", "jira");

    public static string Text(string name) => File.ReadAllText(Path.Combine(Directory, name));

    /// <summary>The fixture without its <c>_note</c>.</summary>
    public static JsonNode Json(string name)
    {
        var node = JsonNode.Parse(Text(name))!;
        if (node is JsonObject obj)
        {
            obj.Remove("_note");
        }

        return node;
    }

    public static JsonObject Object(string name) => Json(name).AsObject();

    /// <summary>The fixtures whose answer is a JSON array keep it under <c>items</c> (next to the note).</summary>
    public static JsonArray Items(string name) => Object(name)["items"]!.AsArray();
}

/// <summary>Collects every log record (level, message, exception) so that a test can look for what must never be there.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _records = new();

    public IReadOnlyList<string> Records => [.. _records];

    public ILogger CreateLogger(string categoryName) => new Capturing(categoryName, _records);

    public void Dispose()
    {
    }

    private sealed class Capturing : ILogger
    {
        private readonly string _category;
        private readonly ConcurrentQueue<string> _records;

        public Capturing(string category, ConcurrentQueue<string> records)
        {
            _category = category;
            _records = records;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var structured = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(' ', pairs.Select(pair => $"{pair.Key}={pair.Value}")) : string.Empty;
            _records.Enqueue($"{logLevel} {_category} {formatter(state, exception)} {structured} {exception}");
        }
    }
}

/// <summary>The adapter built the way the composition root builds it, with captured logs and, if wanted, a clock of the test.</summary>
internal sealed class Harness : IDisposable
{
    private readonly ServiceProvider _provider;

    private Harness(ServiceProvider provider, CapturingLoggerProvider logs, FakeTimeProvider? time)
    {
        _provider = provider;
        Logs = logs;
        Time = time;
        Adapter = provider.GetServices<ITrackerAdapter>().Single();
        Creator = provider.GetServices<ITrackerIssueCreator>().Single();
    }

    public ITrackerAdapter Adapter { get; }

    public ITrackerIssueCreator Creator { get; }

    public CapturingLoggerProvider Logs { get; }

    public FakeTimeProvider? Time { get; }

    public static Harness Create(Action<JiraOptions>? configure = null, bool fakeTime = false)
    {
        var logs = new CapturingLoggerProvider();
        var time = fakeTime ? new FakeTimeProvider(new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero)) : null;

        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        if (time is not null)
        {
            services.AddSingleton<TimeProvider>(time);
        }

        services.AddJiraTracker(configure);
        return new Harness(services.BuildServiceProvider(), logs, time);
    }

    public static ConnectionInfo Connection(string baseUrl, string email = "planner@example.com", string token = "tok-secret-0123456789")
        => new(TrackerType.Jira, baseUrl, null, new ApiTokenCredentials(email, token));

    public T Service<T>()
        where T : notnull => _provider.GetRequiredService<T>();

    public void Dispose() => _provider.Dispose();
}

/// <summary>Moves a <see cref="FakeTimeProvider"/> on while a test waits for pauses of the adapter, so that nobody waits really.</summary>
internal sealed class FakeTimePump : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    private FakeTimePump(FakeTimeProvider time, TimeSpan step)
    {
        _loop = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                time.Advance(step);
                try
                {
                    await Task.Delay(2, _stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        });
    }

    public static FakeTimePump Start(FakeTimeProvider time, TimeSpan? step = null) => new(time, step ?? TimeSpan.FromMilliseconds(250));

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _loop;
        _stop.Dispose();
    }
}
