using System.Globalization;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.JiraSeed;

/// <summary>One issue to be created in Jira, taken from the demo dataset.</summary>
internal sealed record SeedIssue(
    string SourceKey,
    string IssueType,
    string Summary,
    string Description,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    int? OriginalEstimateMinutes,
    int? TimeSpentMinutes,
    string Resolution,
    DateTimeOffset CreatedAt,
    DateTimeOffset CompletedAt,
    FakeIssueCategory Category,
    TargetSource? TargetSource)
{
    /// <summary>When the logged work started: the logged time before the completion.</summary>
    public DateTimeOffset? WorkStartedAt => TimeSpentMinutes is { } minutes ? CompletedAt.AddMinutes(-minutes) : null;
}

/// <summary>
/// What the tool creates: <see cref="Count"/> completed issues of the demo project <c>DEMO</c>, spread evenly over its history in the order
/// of completion, so the same call gives the same issues. Issues the demo tracker marks as having an inconsistent snapshot are left out: Jira
/// keeps its own history, so that state cannot be reproduced there.
/// </summary>
internal sealed class SeedPlan
{
    public const string SourceProject = "DEMO";
    public const int DefaultCount = 120;

    private SeedPlan(IReadOnlyList<SeedIssue> issues, int candidates, int leftOut)
    {
        Issues = issues;
        Candidates = candidates;
        LeftOutInconsistent = leftOut;
    }

    /// <summary>In the order of creation of the demo tracker: the order in which they are created in Jira.</summary>
    public IReadOnlyList<SeedIssue> Issues { get; }

    /// <summary>The order in which they are completed in Jira: the order of completion of the demo tracker.</summary>
    public IEnumerable<SeedIssue> InCompletionOrder => Issues.OrderBy(issue => issue.CompletedAt).ThenBy(issue => Number(issue.SourceKey));

    public int Count => Issues.Count;

    public int Candidates { get; }

    public int LeftOutInconsistent { get; }

    public IReadOnlyList<string> ComponentNames
        => [.. Issues.SelectMany(issue => issue.Components).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)];

    public IReadOnlyList<string> IssueTypeNames
        => [.. Issues.Select(issue => issue.IssueType).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    public static SeedPlan Build(int count) => Build(StandardFakeDataSource.Dataset, count);

    public static SeedPlan Build(FakeDataset dataset, int count)
    {
        var project = dataset.Projects.Single(p => p.Key == SourceProject);
        var truth = dataset.Truth[SourceProject];

        var completed = project.Issues.Where(issue => issue.IsDone && issue.CompletedAt is not null).ToList();
        var candidates = completed
            .Where(issue => truth.ByKey(issue.Key).Category != FakeIssueCategory.SnapshotInconsistent)
            .OrderBy(issue => issue.CompletedAt)
            .ThenBy(issue => Number(issue.Key))
            .ToList();

        if (count < 1 || count > candidates.Count)
        {
            throw new SeedException($"--count має бути від 1 до {candidates.Count}.");
        }

        var picked = Enumerable.Range(0, count)
            .Select(i => candidates[(int)((long)i * candidates.Count / count)])
            .OrderBy(issue => Number(issue.Key))
            .Select(issue => From(issue, truth.ByKey(issue.Key)))
            .ToList();

        return new SeedPlan(picked, candidates.Count, completed.Count - candidates.Count);
    }

    private static SeedIssue From(TrackerIssue issue, FakeIssueTruth truth)
        => new(
            issue.Key,
            issue.IssueType,
            issue.Summary,
            issue.DescriptionPlain,
            issue.Components,
            issue.Labels,
            issue.OriginalEstimateMinutes,
            issue.TimeSpentMinutes,
            issue.Resolution ?? "Done",
            issue.CreatedAt,
            issue.CompletedAt!.Value,
            truth.Category,
            truth.TargetSource);

    private static int Number(string key) => int.Parse(key.AsSpan(key.LastIndexOf('-') + 1), CultureInfo.InvariantCulture);
}
