using System.Globalization;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake.Tests.Support;

/// <summary>
/// Small data sources for tests of the adapter: start from the standard projects or from nothing, then re-cut an issue into a
/// reopened one, remove it, or add a new one. Never changes the shared standard dataset (records are copied).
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

    /// <summary>One project with the six listed statuses and the given issues.</summary>
    public static FakeSourceBuilder With(string projectKey, params TrackerIssue[] issues)
        => new([new FakeProjectData("20001", projectKey, projectKey + " project", DatasetAccess.Project("DEMO").Statuses, issues)]);

    /// <summary>A completed issue with the plain path To Do, In Progress, Done; the last update is <paramref name="updatedAt"/>.</summary>
    public static TrackerIssue Completed(string projectKey, int number, DateTimeOffset updatedAt)
    {
        var created = updatedAt.AddDays(-3);
        var started = created.AddDays(1);
        var done = updatedAt.AddHours(-1);

        return Build(projectKey, number, created, updatedAt, new TrackerStatusRef("6", "Done"), TrackerCategory.Done, "Done",
        [
            Move(started, "1", "To Do", "2", "In Progress"),
            Move(done, "2", "In Progress", "6", "Done"),
        ]);
    }

    /// <summary>An issue that is still in "To Do".</summary>
    public static TrackerIssue Open(string projectKey, int number, DateTimeOffset createdAt)
        => Build(projectKey, number, createdAt, createdAt.AddHours(1), new TrackerStatusRef("1", "To Do"), TrackerCategory.ToDo, null, []);

    /// <summary>Moves a completed issue back to "In Progress" at <paramref name="at"/> (the case of plan 06: a reopened issue).</summary>
    public FakeSourceBuilder Reopen(string projectKey, string issueKey, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with
        {
            CurrentStatus = new TrackerStatusRef("2", "In Progress"),
            CurrentStatusCategory = TrackerCategory.InProgress,
            Resolution = null,
            UpdatedAt = at,
            Changes = [.. issue.Changes, Move(at, "6", "Done", "2", "In Progress")],
        });

    /// <summary>Moves an open issue to "Done" at <paramref name="at"/>: the status chain stays whole and the issue counts as updated then.</summary>
    public FakeSourceBuilder Complete(string projectKey, string issueKey, DateTimeOffset at)
        => Replace(projectKey, issueKey, issue => issue with
        {
            CurrentStatus = new TrackerStatusRef("6", "Done"),
            CurrentStatusCategory = TrackerCategory.Done,
            Resolution = "Done",
            UpdatedAt = at,
            Changes = [.. issue.Changes, Move(at, issue.CurrentStatus.ExternalId, issue.CurrentStatus.Name, "6", "Done")],
        });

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

    private static TrackerChange Move(DateTimeOffset at, string fromId, string from, string toId, string to)
        => new(at, "status", TrackerFields.Status, fromId, from, toId, to, "acc-1");

    private static TrackerIssue Build(
        string projectKey,
        int number,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt,
        TrackerStatusRef current,
        TrackerCategory category,
        string? resolution,
        IReadOnlyList<TrackerChange> changes)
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
            Resolution: resolution,
            OriginalEstimateMinutes: null,
            TimeSpentMinutes: null,
            StoryPoints: null,
            CurrentStatus: current,
            CurrentStatusCategory: category,
            Snapshot: new CreationSnapshot("Task", ["api"], ["test"], $"Task number {number}", "A hand-made issue."),
            SnapshotQuality: SnapshotQuality.Reliable,
            InitialStatus: new TrackerStatusRef("1", "To Do"),
            InitialAssigneeId: null,
            InitialStoryPoints: null,
            BotAccountIds: ["bot-automation"],
            Changes: changes);
}
