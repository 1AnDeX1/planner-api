using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.IntegrationTests.Support;

/// <summary>A project and two people, saved in a fresh database, plus builders of valid issues (plan 13: no statuses, no timeline).</summary>
internal sealed record IssueWorld(
    string ConnectionString,
    Guid ProjectId,
    Guid ConnectionId,
    Guid Alice,
    Guid Bob)
{
    /// <summary>An instant on 2026-03-{day} (UTC).</summary>
    public static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 3, day, hour, minute, 0, TimeSpan.Zero);

    public IssueCurrentState State(
        string externalId = "10001",
        string key = "SCRUM-1",
        string summary = "Налаштувати експорт звітів у CSV",
        int? timeSpentMinutes = 90,
        int? estimateMinutes = 120,
        bool isDone = true)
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
            isDone,
            isDone ? At(3, 15) : null,
            false,
            isDone ? "Done" : null,
            estimateMinutes,
            3.5m,
            timeSpentMinutes,
            isDone ? Bob : null,
            SnapshotQuality.Reliable,
            At(4, 12),
            $"https://tracker.example/browse/{key}");

    /// <summary>A completed issue with a worklog of 90 minutes, an estimate of 120 and a snapshot.</summary>
    public Issue NewIssue(
        string externalId = "10001",
        string key = "SCRUM-1",
        string summary = "Налаштувати експорт звітів у CSV",
        int? timeSpentMinutes = 90,
        int? estimateMinutes = 120,
        bool isDone = true)
    {
        var issue = Issue.Create(ProjectId, State(externalId, key, summary, timeSpentMinutes, estimateMinutes, isDone), EligibilitySettings.Default, TestData.Now);
        issue.ReplaceFeatures(IssueFeaturesBuilder.Build(
            new CreationSnapshot("Bug", ["Backend", "api"], ["csv", "export"], summary, "Large files only"),
            new StoryPointsAtCreation(3.5m, StoryPointsOrigin.Creation),
            ComplexityMapping.Create(ComplexitySource.Manual, TestData.Now, [new ComplexityRule(0, 99999.99m, 6)]),
            1,
            TestData.Now));
        return issue;
    }

    public static async Task<IssueWorld> CreateAsync(PostgresFixture postgres)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, connection, project) = await TestData.AddProjectAsync(db);

        var alice = TrackerPerson.Create(connection.Id, "acc-alice", false, TestData.Now);
        var bob = TrackerPerson.Create(connection.Id, "acc-bob", false, TestData.Now);
        db.TrackerPeople.AddRange(alice, bob);
        await db.SaveChangesAsync();

        return new IssueWorld(connectionString, project.Id, connection.Id, alice.Id, bob.Id);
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
