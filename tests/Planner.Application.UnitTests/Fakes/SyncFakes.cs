using Planner.Application.Abstractions.Jobs;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Sync;
using Planner.Domain.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Application.UnitTests.Fakes;

/// <summary>
/// A unit of work without a database: the work runs, and the actions registered with <c>OnCommitted</c> run after a successful one
/// (or when a test calls <see cref="CommitAsync"/> for a handler that was not wrapped in <c>ExecuteAsync</c>).
/// </summary>
internal sealed class FakeUnitOfWork : IUnitOfWork
{
    private readonly List<Func<CancellationToken, Task>> _pending = [];

    public int Flushes { get; private set; }

    public int PendingCount => _pending.Count;

    public async Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> work, CancellationToken ct)
    {
        var result = await work(ct);
        if (result.IsFailure)
        {
            _pending.Clear();
            return result;
        }

        await CommitAsync(ct);
        return result;
    }

    public Task FlushAsync(CancellationToken ct)
    {
        Flushes++;
        return Task.CompletedTask;
    }

    public void OnCommitted(Func<CancellationToken, Task> action) => _pending.Add(action);

    /// <summary>Runs (and forgets) the registered after-commit actions, as the real unit of work does after a commit.</summary>
    public async Task CommitAsync(CancellationToken ct)
    {
        var actions = _pending.ToArray();
        _pending.Clear();
        foreach (var action in actions)
        {
            await action(ct);
        }
    }
}

internal sealed class RecordingRecomputeRequester : IRecomputeRequester
{
    public List<Guid> Requests { get; } = [];

    public Task RequestAsync(Guid projectId, CancellationToken ct)
    {
        Requests.Add(projectId);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingJobScheduler : IJobScheduler
{
    public List<Guid> Enqueued { get; } = [];

    public bool Fails { get; set; }

    public string EnqueueSync(Guid syncRunId)
    {
        if (Fails)
        {
            throw new InvalidOperationException("The job server is down.");
        }

        Enqueued.Add(syncRunId);
        return $"job-{Enqueued.Count}";
    }
}

internal sealed class InMemorySyncRunRepository : ISyncRunRepository
{
    public List<SyncRun> Items { get; } = [];

    public Task<SyncRun?> GetAsync(Guid id, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(run => run.Id == id));

    public Task<bool> HasActiveAsync(Guid projectId, CancellationToken ct)
        => Task.FromResult(Items.Any(run => run.ProjectId == projectId && run.IsActive));

    public Task<int> FailStaleAsync(Guid projectId, DateTimeOffset olderThan, DateTimeOffset now, CancellationToken ct)
    {
        var stale = Items.Where(run => run.ProjectId == projectId && run.IsActive && (run.StartedAt ?? run.CreatedAt) < olderThan).ToArray();
        foreach (var run in stale)
        {
            run.Fail(now, "stale", "the run did not finish in time");
        }

        return Task.FromResult(stale.Length);
    }

    public void Add(SyncRun run) => Items.Add(run);
}

/// <summary>The schedule read from the in-memory projects and runs, by the rules the port states (the SQL is tested against PostgreSQL).</summary>
internal sealed class InMemorySyncScheduleQueries : ISyncScheduleQueries
{
    private readonly InMemoryProjectRepository _projects;
    private readonly InMemorySyncRunRepository _runs;
    private readonly InMemoryConnectionRepository _connections;

    public InMemorySyncScheduleQueries(InMemoryProjectRepository projects, InMemorySyncRunRepository runs, InMemoryConnectionRepository connections)
    {
        _projects = projects;
        _runs = runs;
        _connections = connections;
    }

    public Task<IReadOnlyList<ScheduledProject>> ListScheduledAsync(CancellationToken ct)
        => Task.FromResult<IReadOnlyList<ScheduledProject>>(
            [.. _projects.Items.Where(project => project.AutoSyncMode != AutoSyncMode.Off && project.ArchivedAt is null).Select(Row)]);

    public Task<ScheduledProject?> GetAsync(Guid projectId, CancellationToken ct)
        => Task.FromResult(_projects.Items.Where(project => project.Id == projectId).Select(Row).FirstOrDefault());

    public Task<ImportHistory> GetImportHistoryAsync(Guid projectId, DateTimeOffset weekStart, CancellationToken ct)
    {
        var imports = _runs.Items.Where(run => run.ProjectId == projectId && run.Kind != SyncKind.Recompute).ToList();
        var last = imports.Where(run => run.Status == SyncStatus.Succeeded).MaxBy(run => run.CreatedAt);
        var failed = imports.Where(run => run.Status == SyncStatus.Failed && (last is null || run.CreatedAt > last.CreatedAt)).ToList();
        var fullDone = imports.Any(run => run.Kind == SyncKind.Full
                                          && run.CreatedAt >= weekStart
                                          && (run.RequestedByUserId is null || run.Status == SyncStatus.Succeeded));
        var connectionId = _projects.Items.Single(project => project.Id == projectId).ConnectionId;
        var replaced = _connections.Items.FirstOrDefault(connection => connection.Id == connectionId)?.CredentialsUpdatedAt;
        var scheduled = failed
            .Where(run => run.RequestedByUserId is null && (replaced is null || (run.StartedAt ?? run.CreatedAt) > replaced))
            .ToList();
        return Task.FromResult(new ImportHistory(
            last?.CreatedAt,
            last?.FinishedAt,
            failed.Count,
            fullDone,
            scheduled.Max(run => run.FinishedAt),
            scheduled.Any(run => run.ErrorCode == "tracker.credentials_rejected")));
    }

    private static ScheduledProject Row(Project project)
        => new(project.Id, project.AutoSyncMode, project.LastFullSyncAt is not null, project.ArchivedAt is not null);
}

internal sealed class InMemoryIssueRepository : IIssueRepository
{
    public int Locks { get; private set; }

    public Task<IReadOnlyList<Issue>> ListAsync(IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<Issue>>([]);

    public void Release(IReadOnlyCollection<Issue> issues)
    {
    }


    public Task LockFeaturesAsync(Guid projectId, CancellationToken ct)
    {
        Locks++;
        return Task.CompletedTask;
    }

    public List<Issue> Items { get; } = [];

    public Task<Issue?> GetByExternalIdAsync(Guid projectId, string externalId, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(issue => issue.ProjectId == projectId && issue.ExternalId == externalId));

    public Task<Issue?> GetAsync(Guid issueId, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(issue => issue.Id == issueId));

    public void Add(Issue issue) => Items.Add(issue);
}

internal sealed class InMemoryTrackerPersonRepository : ITrackerPersonRepository
{
    public List<TrackerPerson> Items { get; } = [];

    public Task<IReadOnlyDictionary<string, TrackerPerson>> GetOrCreateAsync(
        Guid connectionId,
        IReadOnlyCollection<string> externalIds,
        IReadOnlyCollection<string> botExternalIds,
        DateTimeOffset now,
        CancellationToken ct)
    {
        foreach (var accountId in externalIds.Distinct(StringComparer.Ordinal))
        {
            if (!Items.Any(person => person.ConnectionId == connectionId && person.ExternalAccountId == accountId))
            {
                Items.Add(TrackerPerson.Create(connectionId, accountId, botExternalIds.Contains(accountId), now));
            }
        }

        IReadOnlyDictionary<string, TrackerPerson> result = Items
            .Where(person => person.ConnectionId == connectionId && externalIds.Contains(person.ExternalAccountId))
            .ToDictionary(person => person.ExternalAccountId, StringComparer.Ordinal);
        return Task.FromResult(result);
    }

    public Task<TrackerPerson?> GetLinkedAsync(Guid connectionId, Guid userId, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(person => person.ConnectionId == connectionId && person.LinkedUserId == userId));

    public Task<IReadOnlySet<Guid>> ListBotIdsAsync(Guid connectionId, CancellationToken ct)
        => Task.FromResult<IReadOnlySet<Guid>>(Items.Where(person => person.ConnectionId == connectionId && person.IsBot).Select(person => person.Id).ToHashSet());
}


internal static class SyncIds
{
    public static Guid NewId() => Ids.New();
}
