using Planner.Domain.Issues;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Builders;

/// <summary>Valid issues and the status set of the scenarios of plan 04 (To Do, In Progress, Code Review, Blocked, Done).</summary>
internal static class IssueBuilder
{
    public static readonly DateTimeOffset Now = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);

    public static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static readonly Guid ProjectId = Guid.Parse("00000000-0000-0000-0000-00000000f001");

    public static readonly Guid ToDo = Guid.Parse("00000000-0000-0000-0000-000000000011");
    public static readonly Guid InProgress = Guid.Parse("00000000-0000-0000-0000-000000000012");
    public static readonly Guid CodeReview = Guid.Parse("00000000-0000-0000-0000-000000000013");
    public static readonly Guid Blocked = Guid.Parse("00000000-0000-0000-0000-000000000014");
    public static readonly Guid Done = Guid.Parse("00000000-0000-0000-0000-000000000015");

    public static readonly Guid Alice = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    public static readonly Guid Bob = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    public static readonly Guid Robot = Guid.Parse("00000000-0000-0000-0000-0000000000c3");

    /// <summary>A local time of Europe/Kyiv as an instant (2026-03-02 is a Monday; Kyiv is on UTC+2 until 2026-03-29).</summary>
    public static DateTimeOffset Local(int day, int hour, int minute = 0)
    {
        var local = new DateTime(2026, 3, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local));
    }

    public static DateTimeOffset Mon(int hour, int minute = 0) => Local(2, hour, minute);

    public static DateTimeOffset Tue(int hour, int minute = 0) => Local(3, hour, minute);

    public static DateTimeOffset Wed(int hour, int minute = 0) => Local(4, hour, minute);

    public static IReadOnlyDictionary<Guid, StatusInfo> Statuses(StatusRole codeReview = StatusRole.InWork)
        => new Dictionary<Guid, StatusInfo>
        {
            [ToDo] = new(ToDo, StatusRole.NotCounted, TrackerCategory.ToDo),
            [InProgress] = new(InProgress, StatusRole.InWork, TrackerCategory.InProgress),
            [CodeReview] = new(CodeReview, codeReview, TrackerCategory.InProgress),
            [Blocked] = new(Blocked, StatusRole.Waiting, TrackerCategory.InProgress),
            [Done] = new(Done, StatusRole.NotCounted, TrackerCategory.Done),
        };

    public static RecalcContext Context(
        StatusRole codeReview = StatusRole.InWork,
        int mappingVersion = 1,
        EligibilitySettings? eligibility = null,
        params Guid[] bots)
        => new(Statuses(codeReview), WorkCalendar.Default, eligibility ?? EligibilitySettings.Default, mappingVersion, bots.ToHashSet());

    public static IssueCurrentState State(
        string externalId = "10001",
        string key = "SCRUM-1",
        string issueType = "Bug",
        string summary = "Export report to CSV fails",
        string? resolution = "Done",
        SnapshotQuality snapshotQuality = SnapshotQuality.Reliable,
        decimal? storyPoints = 3m)
        => new(
            externalId,
            key,
            issueType,
            "High",
            "SCRUM-100",
            summary,
            "Large files only",
            ["Backend", "api"],
            ["csv"],
            Mon(9),
            resolution,
            120,
            storyPoints,
            90,
            Done,
            snapshotQuality,
            Wed(12),
            "https://tracker.example/browse/SCRUM-1");

    public static Issue NewIssue(IssueCurrentState? state = null) => Issue.Create(ProjectId, state ?? State(), Now);

    /// <summary>The issue with the timeline built from the given status transitions (created Monday 09:00 in To Do).</summary>
    public static Issue WithTimeline(params (DateTimeOffset At, Guid Status)[] transitions)
        => WithTimeline(NewIssue(), null, transitions);

    public static Issue WithTimeline(Issue issue, Guid? person, params (DateTimeOffset At, Guid Status)[] transitions)
    {
        issue.ReplaceTimeline(TimelineBuilder.Build(
            Mon(9),
            ToDo,
            person,
            transitions.Select(t => new StatusTransition(t.At, t.Status)).ToArray(),
            []));
        return issue;
    }
}
