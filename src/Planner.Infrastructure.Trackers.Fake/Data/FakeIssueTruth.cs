using Planner.Domain.Issues;

namespace Planner.Infrastructure.Trackers.Fake.Data;

/// <summary>Why a generated issue is (or is not) usable as an analog; what the generator meant it to be.</summary>
public enum FakeIssueCategory
{
    Eligible,
    ExcludedResolution,
    BelowMinThreshold,

    /// <summary>Done, with neither logged time nor an estimate.</summary>
    NoTarget,
    SnapshotInconsistent,

    /// <summary>Not completed (in progress or to do).</summary>
    Open,
}

/// <summary>
/// What the generator knows about an issue and a tracker never tells: the target time the issue was built to have (the logged time,
/// else the estimate: the same chain the system applies, here computed by the generator) and where it came from, the origin of the
/// story points of its snapshot, and the reason for its eligibility.
/// </summary>
/// <param name="TargetMinutes">The logged time when it is above zero, else the estimate; <c>null</c> when the issue has neither.</param>
/// <param name="TargetSource">Where <paramref name="TargetMinutes"/> comes from; <c>null</c> together with it.</param>
/// <param name="StoryPointsOrigin">Creation: the story points were there at creation; FirstSet: set later; None: never set.</param>
public sealed record FakeIssueTruth(
    string Key,
    FakeIssueCategory Category,
    int? TargetMinutes,
    TargetSource? TargetSource,
    StoryPointsOrigin StoryPointsOrigin,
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
