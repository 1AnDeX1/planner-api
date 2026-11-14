namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>Why a generated issue is (or is not) usable as an analog; what the generator meant it to be.</summary>
public enum FakeIssueCategory
{
    Eligible,
    ExcludedResolution,
    BelowMinThreshold,
    NoInWorkTime,
    SnapshotInconsistent,

    /// <summary>Not completed (in progress or to do).</summary>
    Open,
}

/// <summary>
/// What the generator knows about an issue and a tracker never tells: the active time it was built to have, with the default
/// roles (<c>In Progress</c> = in work, the rest not counted) and the default calendar, and the reason for its eligibility.
/// </summary>
/// <param name="ActiveMinutes">Working minutes in <c>In Progress</c>; for a reopened issue both stays added; 0 for an open issue and for <c>NoInWorkTime</c>.</param>
public sealed record FakeIssueTruth(
    string Key,
    FakeIssueCategory Category,
    int ActiveMinutes,
    bool Reopened,
    bool UsesHistoricalStatus,
    string Theme,
    int Complexity);

/// <summary>The truth of one project: a row per issue, in the order of the issues.</summary>
public sealed class FakeProjectTruth
{
    private readonly Dictionary<string, FakeIssueTruth> _byKey;

    public FakeProjectTruth(IReadOnlyList<FakeIssueTruth> issues)
    {
        Issues = issues;
        _byKey = issues.ToDictionary(truth => truth.Key, StringComparer.Ordinal);
    }

    public IReadOnlyList<FakeIssueTruth> Issues { get; }

    public FakeIssueTruth ByKey(string key) => _byKey[key];

    public int CountByCategory(FakeIssueCategory category) => Issues.Count(truth => truth.Category == category);
}
