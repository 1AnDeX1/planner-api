namespace Planner.Domain.Forecasting.Model;

/// <summary>
/// The usable history of a project at one <see cref="IndexVersion"/>, in one <see cref="Variant"/> of the features (plan 20), by completion time ascending. Immutable and shared between
/// requests, so <see cref="Find"/> builds its index once, safely for concurrent callers.
/// </summary>
public sealed class HistorySnapshot
{
    private readonly Lazy<IReadOnlyDictionary<Guid, HistoricalIssue>> _byId;
    private readonly Lazy<DateTimeOffset?> _newest;

    public HistorySnapshot(Guid projectId, int indexVersion, IReadOnlyList<HistoricalIssue> issues, FeatureVariant variant = FeatureVariant.Creation)
    {
        ArgumentNullException.ThrowIfNull(issues);

        ProjectId = projectId;
        IndexVersion = indexVersion;
        Variant = variant;
        Issues = issues;
        _byId = new Lazy<IReadOnlyDictionary<Guid, HistoricalIssue>>(
            () => issues.ToDictionary(issue => issue.Id),
            LazyThreadSafetyMode.ExecutionAndPublication);
        _newest = new Lazy<DateTimeOffset?>(
            () => issues.Count == 0 ? null : issues.Max(issue => issue.CompletedAt),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public Guid ProjectId { get; }

    public int IndexVersion { get; }

    /// <summary>Whose features the issues carry: as at creation, or as they are now. The model of one variant is never used with the other.</summary>
    public FeatureVariant Variant { get; }

    public IReadOnlyList<HistoricalIssue> Issues { get; }

    /// <summary>The completion time of the newest issue; null for an empty history. A model built from the whole history is valid for every moment after it.</summary>
    public DateTimeOffset? NewestCompletedAt => _newest.Value;

    public HistoricalIssue? Find(Guid id) => _byId.Value.GetValueOrDefault(id);
}
