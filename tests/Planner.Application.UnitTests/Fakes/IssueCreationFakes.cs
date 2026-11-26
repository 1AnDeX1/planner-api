using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;

namespace Planner.Application.UnitTests.Fakes;

/// <summary>A spy on the write port: remembers every request and the token it came with; answers what a test says.</summary>
internal sealed class SpyIssueCreator : ITrackerIssueCreator
{
    private int _calls;

    public TrackerType Type => TrackerType.Jira;

    public List<CreateIssueRequest> Requests { get; } = [];

    public List<CancellationToken> Tokens { get; } = [];

    public Result<CreatedIssue>? Answer { get; set; }

    /// <summary>Runs before the answer: lets a test block, cancel or change something while "the tracker works".</summary>
    public Func<Task>? WhileCreating { get; set; }

    public async Task<Result<CreatedIssue>> CreateIssueAsync(ConnectionInfo connection, CreateIssueRequest request, CancellationToken ct)
    {
        var number = 900 + Interlocked.Increment(ref _calls);
        lock (Requests)
        {
            Requests.Add(request);
            Tokens.Add(ct);
        }

        if (WhileCreating is { } hook)
        {
            await hook();
        }

        return Answer ?? new CreatedIssue($"DEMO-{number}", new Uri($"https://acme.atlassian.net/browse/DEMO-{number}"), [], [], false);
    }
}

internal sealed class FakeIssueCreatorFactory : ITrackerIssueCreatorFactory
{
    private readonly ITrackerIssueCreator[] _creators;

    public FakeIssueCreatorFactory(params ITrackerIssueCreator[] creators)
    {
        _creators = creators;
    }

    public ITrackerIssueCreator? Get(TrackerType type) => _creators.FirstOrDefault(creator => creator.Type == type);
}

/// <summary>Keeps what a handler logged: the level and the finished message.</summary>
internal sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Records { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Records.Add((logLevel, formatter(state, exception) + exception));
}

/// <summary>A unit of work whose commit throws, as a database that went away would.</summary>
internal sealed class BrokenUnitOfWork : IUnitOfWork
{
    public Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> work, CancellationToken ct)
        => throw new InvalidOperationException("secret value of a row");

    public Task FlushAsync(CancellationToken ct) => Task.CompletedTask;

    public void OnCommitted(Func<CancellationToken, Task> action)
    {
    }
}
