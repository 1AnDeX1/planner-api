using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.IntegrationTests.Support;

/// <summary>A project with its statuses and two people, saved in a fresh database, plus builders of valid issues.</summary>
internal sealed record IssueWorld(
    string ConnectionString,
    Guid ProjectId,
    Guid ConnectionId,
    Guid ToDo,
    Guid InProgress,
    Guid Blocked,
    Guid Done,
    Guid Alice,
    Guid Bob)
{
    public static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    /// <summary>A local time of Europe/Kyiv on 2026-03-{day} (UTC+2 all through the first half of March).</summary>
    public static DateTimeOffset At(int day, int hour, int minute = 0)
    {
        var local = new DateTime(2026, 3, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local));
    }

    public IReadOnlyDictionary<Guid, StatusInfo> Statuses => new Dictionary<Guid, StatusInfo>
    {
        [ToDo] = new(ToDo, StatusRole.NotCounted, TrackerCategory.ToDo),
        [InProgress] = new(InProgress, StatusRole.InWork, TrackerCategory.InProgress),
        [Blocked] = new(Blocked, StatusRole.Waiting, TrackerCategory.InProgress),
        [Done] = new(Done, StatusRole.NotCounted, TrackerCategory.Done),
    };

    public RecalcContext Context(int mappingVersion = 1)
        => new(Statuses, WorkCalendar.Default, EligibilitySettings.Default, mappingVersion, new HashSet<Guid>());

    public IssueCurrentState State(string externalId = "10001", string key = "SCRUM-1", string summary = "Налаштувати експорт звітів у CSV")
        => new(
            externalId,
            key,
            "Bug",
            "High",
            "SCRUM-100",
            summary,
            "Large files only",
            ["Backend", "api"],
            ["csv", "export"],
            At(2, 9),
            "Done",
            120,
            3.5m,
            90,
            Done,
            SnapshotQuality.Reliable,
            At(4, 12),
            $"https://tracker.example/browse/{key}");

    /// <summary>An issue with five intervals (to do, in progress, blocked, in progress, done), a snapshot and a calculated result.</summary>
    public Issue NewIssue(string externalId = "10001", string key = "SCRUM-1", string summary = "Налаштувати експорт звітів у CSV")
    {
        var issue = Issue.Create(ProjectId, State(externalId, key, summary), TestData.Now);
        issue.ReplaceTimeline(TimelineBuilder.Build(
            At(2, 9),
            ToDo,
            Alice,
            [new(At(2, 10), InProgress), new(At(2, 16), Blocked), new(At(3, 10), InProgress), new(At(3, 15), Done)],
            [new(At(3, 10), Bob)]));
        issue.ReplaceFeatures(IssueFeaturesBuilder.Build(
            new CreationSnapshot("Bug", ["Backend", "api"], ["csv", "export"], summary, "Large files only"),
            3.5m,
            ComplexityMapping.Create(ComplexitySource.Manual, TestData.Now, [new ComplexityRule(0, 99999.99m, 6)]),
            1,
            TestData.Now));
        issue.Recalculate(Context(), TestData.Now);
        return issue;
    }

    public static async Task<IssueWorld> CreateAsync(PostgresFixture postgres)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, connection, project) = await TestData.AddProjectAsync(db);

        var toDo = project.UpsertStatus("1", "To Do", TrackerCategory.ToDo, 0, true, StatusRole.NotCounted, TestData.Now);
        var inProgress = project.UpsertStatus("2", "In Progress", TrackerCategory.InProgress, 1, true, StatusRole.InWork, TestData.Now);
        var blocked = project.UpsertStatus("3", "Blocked", TrackerCategory.InProgress, 2, true, StatusRole.Waiting, TestData.Now);
        var done = project.UpsertStatus("4", "Done", TrackerCategory.Done, 3, true, StatusRole.NotCounted, TestData.Now);

        var alice = TrackerPerson.Create(connection.Id, "acc-alice", false, TestData.Now);
        var bob = TrackerPerson.Create(connection.Id, "acc-bob", false, TestData.Now);
        db.TrackerPeople.AddRange(alice, bob);
        await db.SaveChangesAsync();

        return new IssueWorld(connectionString, project.Id, connection.Id, toDo.Id, inProgress.Id, blocked.Id, done.Id, alice.Id, bob.Id);
    }

    public async Task<Issue> SaveNewIssueAsync(string externalId = "10001", string key = "SCRUM-1", string summary = "Налаштувати експорт звітів у CSV")
    {
        await using var db = PostgresFixture.CreateContext(ConnectionString);
        var issue = NewIssue(externalId, key, summary);
        db.Issues.Add(issue);
        await db.SaveChangesAsync();
        return issue;
    }

    public AppDbContext OpenContext() => PostgresFixture.CreateContext(ConnectionString);
}
