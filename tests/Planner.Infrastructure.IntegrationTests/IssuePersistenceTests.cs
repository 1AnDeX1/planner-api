using Microsoft.EntityFrameworkCore;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>The issue and its snapshot through the database (plan 13: the target time and its source, no statuses, no timeline, no raw history).</summary>
[Collection(PostgresCollectionDefinition.Name)]
public class IssuePersistenceTests
{
    private readonly PostgresFixture _postgres;

    public IssuePersistenceTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DockerFact]
    public async Task Issue_WithItsSnapshot_RoundTrips()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        var saved = await world.SaveNewIssueAsync();

        await using var db = world.OpenContext();
        var loaded = await new IssueRepository(db).GetByExternalIdAsync(world.ProjectId, "10001", Ct);

        loaded.ShouldNotBeNull();
        loaded.Id.ShouldBe(saved.Id);
        loaded.Components.ShouldBe(["Backend", "api"]);
        loaded.Labels.ShouldBe(["csv", "export"]);
        loaded.StoryPoints.ShouldBe(3.5m);
        loaded.IsDone.ShouldBeTrue();
        loaded.CompletedAt.ShouldBe(IssueWorld.At(3, 15));
        loaded.CompletionBeforeCreated.ShouldBeFalse();
        loaded.TimeSpentMinutes.ShouldBe(90);
        loaded.OriginalEstimateMinutes.ShouldBe(120);
        loaded.TargetMinutes.ShouldBe(90);
        loaded.TargetSource.ShouldBe(TargetSource.Worklog);
        loaded.PrimaryPersonId.ShouldBe(world.Bob);
        loaded.IsEligible.ShouldBeTrue();
        loaded.IneligibleReason.ShouldBeNull();
        loaded.SnapshotQuality.ShouldBe(SnapshotQuality.Reliable);

        var features = loaded.Features.ShouldNotBeNull();
        features.IssueType.ShouldBe("bug");
        features.Components.ShouldBe(["api", "backend"]);
        features.Tokens.ShouldNotBeEmpty();
        features.StoryPoints.ShouldBe(3.5m);
        features.StoryPointsOrigin.ShouldBe(StoryPointsOrigin.Creation);
        features.Complexity.ShouldBe(6);
    }

    [DockerFact]
    public async Task TargetSourceAndReason_AreStoredInSnakeCase()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        await using (var db = world.OpenContext())
        {
            db.Issues.Add(world.NewIssue("1", "SCRUM-1"));
            db.Issues.Add(world.NewIssue("2", "SCRUM-2", timeSpentMinutes: null));
            db.Issues.Add(world.NewIssue("3", "SCRUM-3", timeSpentMinutes: null, estimateMinutes: null));
            db.Issues.Add(world.NewIssue("4", "SCRUM-4", isDone: false));
            await db.SaveChangesAsync(Ct);
        }

        async Task<(string? Source, string? Reason, int? Minutes)> Row(string id)
            => (
                await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT target_source FROM planner.issue WHERE external_id = @id", ("id", id)),
                await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT ineligible_reason FROM planner.issue WHERE external_id = @id", ("id", id)),
                await Sql.ScalarAsync<int?>(world.ConnectionString, "SELECT target_minutes FROM planner.issue WHERE external_id = @id", ("id", id)));

        (await Row("1")).ShouldBe(("worklog", null, 90));
        (await Row("2")).ShouldBe(("estimate", null, 120));
        (await Row("3")).ShouldBe((null, "no_target", null));
        (await Row("4")).Reason.ShouldBe("not_completed");

        var origin = await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT story_points_origin FROM planner.issue_features LIMIT 1");
        origin.ShouldBe("creation");
    }

    [DockerFact]
    public async Task UpdateCurrentState_ALaterWorklog_IsSavedWithTheNewTarget()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        await using (var db = world.OpenContext())
        {
            db.Issues.Add(world.NewIssue(timeSpentMinutes: null));
            await db.SaveChangesAsync(Ct);
        }

        await using (var db = world.OpenContext())
        {
            var issue = (await new IssueRepository(db).GetByExternalIdAsync(world.ProjectId, "10001", Ct))!;
            issue.TargetSource.ShouldBe(TargetSource.Estimate);
            issue.UpdateCurrentState(world.State(timeSpentMinutes: 300), EligibilitySettings.Default, TestData.Now.AddDays(1));
            await db.SaveChangesAsync(Ct);
        }

        await using var read = world.OpenContext();
        var loaded = await read.Issues.AsNoTracking().SingleAsync(Ct);
        (loaded.TargetMinutes, loaded.TargetSource).ShouldBe((300, TargetSource.Worklog));
    }

    [DockerFact]
    public async Task ApplyComplexity_ChangesOnlyTheSnapshot()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            var issue = (await new IssueRepository(db).GetByExternalIdAsync(world.ProjectId, "10001", Ct))!;
            issue.ApplyComplexity(ComplexityMapping.Create(ComplexitySource.Manual, TestData.Now, [new ComplexityRule(0, 99999.99m, 9)]), 2);
            await db.SaveChangesAsync(Ct);
        }

        await using var read = world.OpenContext();
        var loaded = await read.Issues.AsNoTracking().SingleAsync(Ct);
        loaded.Features!.Complexity.ShouldBe(9);
        loaded.Features.ComplexityMappingVersion.ShouldBe(2);
        loaded.TargetMinutes.ShouldBe(90);
    }

    [DockerFact]
    public async Task ConcurrentUpdates_OfOneIssue_Conflict()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        await world.SaveNewIssueAsync();

        await using var first = world.OpenContext();
        await using var second = world.OpenContext();
        var a = await first.Issues.SingleAsync(Ct);
        var b = await second.Issues.SingleAsync(Ct);

        a.MarkDeletedInTracker(TestData.Now.AddHours(1));
        b.MarkDeletedInTracker(TestData.Now.AddHours(2));
        await first.SaveChangesAsync(Ct);

        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));
    }

    [DockerFact]
    public async Task DeletingTheProject_DeletesItsIssuesAndSnapshots()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            await new ProjectRepository(db).DeleteWithDataAsync(world.ProjectId, Ct);
        }

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue")).ShouldBe(0);
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_features")).ShouldBe(0);
    }
}
