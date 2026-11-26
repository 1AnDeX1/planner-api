using System.Globalization;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake.Tests.Support;

/// <summary>
/// Small data sources for tests of the adapter: start from the standard projects or from nothing, then re-cut an issue into a
/// reopened one, remove it, add a new one, give it a worklog or an estimate. Never changes the shared standard dataset (records are copied).
/// </summary>
internal sealed class FakeSourceBuilder : IFakeDataSource
{
    private readonly List<FakeProjectData> _projects;

    private FakeSourceBuilder(IEnumerable<FakeProjectData> projects)
    {
        _projects = [.. projects];
    }

    public IReadOnlyList<FakeProjectData> Projects => _projects;

    /// <summary>The two standard projects as they are.</summary>
    public static FakeSourceBuilder FromStandard() => new(DatasetAccess.Dataset.Projects);

    /// <summary>One project with the given issues.</summary>
    public static FakeSourceBuilder With(string projectKey, params TrackerIssue[] issues)
        => new([new FakeProjectData("20001", projectKey, projectKey + " project", issues)]);

    /// <summary>A completed issue (done a hour before <paramref name="updatedAt"/>) with a worklog of 120 minutes and an estimate of 90.</summary>
    public static TrackerIssue Completed(string projectKey, int number, DateTimeOffset updatedAt, int? timeSpentMinutes = 120, int? estimateMinutes = 90)
    {
        var created = updatedAt.AddDays(-3);
        return Build(projectKey, number, created, updatedAt, isDone: true, completedAt: updatedAt.AddHours(-1), "Done", timeSpentMinutes, estimateMinutes);
    }

    /// <summary>An issue that is still open.</summary>
    public static TrackerIssue Open(string projectKey, int number, DateTimeOffset createdAt)
        => Build(projectKey, number, createdAt, createdAt.AddHours(1), isDone: false, completedAt: null, null, null, null);

    /// <summary>Takes a completed issue back to work at <paramref name="at"/> (the case of plan 06: a reopened issue).</summary>
    public FakeSourceBuilder Reopen(string projectKey, string issueKey, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with { IsDone = false, CompletedAt = null, Resolution = null, UpdatedAt = at });

    /// <summary>Completes an open issue at <paramref name="at"/>: it counts as updated then.</summary>
    public FakeSourceBuilder Complete(string projectKey, string issueKey, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with { IsDone = true, CompletedAt = at, Resolution = "Done", UpdatedAt = at });

    /// <summary>Sets (or clears) the logged time of an issue; it counts as updated at <paramref name="at"/>.</summary>
    public FakeSourceBuilder WithTimeSpent(string projectKey, string issueKey, int? minutes, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with { TimeSpentMinutes = minutes, UpdatedAt = at });

    /// <summary>Sets (or clears) the original estimate of an issue; it counts as updated at <paramref name="at"/>.</summary>
    public FakeSourceBuilder WithEstimate(string projectKey, string issueKey, int? minutes, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with { OriginalEstimateMinutes = minutes, UpdatedAt = at });

    public FakeSourceBuilder Remove(string projectKey, string issueKey)
    {
        var index = IndexOf(projectKey);
        var project = _projects[index];
        _projects[index] = project with { Issues = [.. project.Issues.Where(issue => issue.Key != issueKey)] };
        return this;
    }

    public FakeSourceBuilder Add(string projectKey, TrackerIssue issue)
    {
        var index = IndexOf(projectKey);
        var project = _projects[index];
        _projects[index] = project with { Issues = [.. project.Issues, issue] };
        return this;
    }

    public FakeSourceBuilder Replace(string projectKey, string issueKey, Func<TrackerIssue, TrackerIssue> change)
    {
        var index = IndexOf(projectKey);
        var project = _projects[index];
        _projects[index] = project with { Issues = [.. project.Issues.Select(issue => issue.Key == issueKey ? change(issue) : issue)] };
        return this;
    }

    private int IndexOf(string projectKey) => _projects.FindIndex(project => project.Key == projectKey);

    private static TrackerIssue Build(
        string projectKey,
        int number,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        bool isDone,
        DateTimeOffset? completedAt,
        string? resolution,
        int? timeSpentMinutes,
        int? estimateMinutes)
        => new(
            ExternalId: (30000 + number).ToString(CultureInfo.InvariantCulture),
            Key: $"{projectKey}-{number}",
            IssueType: "Task",
            Priority: "Medium",
            ParentKey: null,
            Summary: $"Task number {number}",
            DescriptionPlain: "A hand-made issue.",
            Components: ["api"],
            Labels: ["test"],
            CreatedAt: createdAt,
            UpdatedAt: updatedAt,
            IsDone: isDone,
            CompletedAt: completedAt,
            CompletionBeforeCreated: false,
            Resolution: resolution,
            OriginalEstimateMinutes: estimateMinutes,
            TimeSpentMinutes: timeSpentMinutes,
            StoryPoints: null,
            Snapshot: new CreationSnapshot("Task", ["api"], ["test"], $"Task number {number}", "A hand-made issue."),
            SnapshotQuality: SnapshotQuality.Reliable,
            InitialAssigneeId: null,
            InitialStoryPoints: null,
            BotAccountIds: ["bot-automation"],
            Changes: []);
}
