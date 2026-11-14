namespace Planner.Domain.Forecasting.Model;

/// <summary>
/// The usable history of a project at one <see cref="IndexVersion"/>, by completion time ascending. Immutable and shared between
/// requests, so <see cref="Find"/> builds its index once, safely for concurrent callers.
/// </summary>
public sealed class HistorySnapshot
{
    private readonly Lazy<IReadOnlyDictionary<Guid, HistoricalIssue>> _byId;

    public HistorySnapshot(Guid projectId, int indexVersion, IReadOnlyList<HistoricalIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);

        ProjectId = projectId;
        IndexVersion = indexVersion;
        Issues = issues;
        _byId = new Lazy<IReadOnlyDictionary<Guid, HistoricalIssue>>(
            () => issues.ToDictionary(issue => issue.Id),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public Guid ProjectId { get; }

    public int IndexVersion { get; }

    public IReadOnlyList<HistoricalIssue> Issues { get; }

    public HistoricalIssue? Find(Guid id) => _byId.Value.GetValueOrDefault(id);
}
