using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Builders;

/// <summary>Valid issues for the domain tests: what a tracker reports for a completed issue (a logged time, an estimate, a completion date).</summary>
internal static class IssueBuilder
{
    public static readonly DateTimeOffset Now = new(2026, 3, 20, 12, 0, 0, TimeSpan.Zero);

    public static readonly Guid ProjectId = Guid.Parse("00000000-0000-0000-0000-00000000f001");

    public static readonly Guid Alice = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    public static readonly Guid Bob = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    public static readonly Guid Robot = Guid.Parse("00000000-0000-0000-0000-0000000000c3");

    public static readonly DateTimeOffset Created = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset Completed = new(2026, 3, 4, 15, 0, 0, TimeSpan.Zero);

    public static IssueCurrentState State(
        string externalId = "10001",
        string key = "SCRUM-1",
        string issueType = "Bug",
        string summary = "Export report to CSV fails",
        string? resolution = "Done",
        SnapshotQuality snapshotQuality = SnapshotQuality.Reliable,
        decimal? storyPoints = 3m,
        bool isDone = true,
        DateTimeOffset? completedAt = null,
        bool completionBeforeCreated = false,
        int? timeSpentMinutes = 90,
        int? estimateMinutes = 120,
        Guid? person = null)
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
            Created,
            isDone,
            isDone ? completedAt ?? Completed : completedAt,
            completionBeforeCreated,
            resolution,
            estimateMinutes,
            storyPoints,
            timeSpentMinutes,
            person,
            snapshotQuality,
            Completed.AddHours(1),
            "https://tracker.example/browse/SCRUM-1");

    public static Issue NewIssue(IssueCurrentState? state = null, EligibilitySettings? settings = null)
        => Issue.Create(ProjectId, state ?? State(), settings ?? EligibilitySettings.Default, Now);
}
