using Microsoft.EntityFrameworkCore;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class IssuePersistenceTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DockerFact]
    public async Task Issue_RoundTripsWithSnapshotAndFiveIntervals()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        await using var db = world.OpenContext();
        var loaded = await new IssueRepository(db).GetAsync(saved.Id, Ct);

        loaded.ShouldNotBeNull();
        loaded.ProjectId.ShouldBe(world.ProjectId);
        loaded.ExternalId.ShouldBe("10001");
        loaded.ExternalKey.ShouldBe("SCRUM-1");
        loaded.IssueType.ShouldBe("Bug");
        loaded.Priority.ShouldBe("High");
        loaded.ParentExternalKey.ShouldBe("SCRUM-100");
        loaded.Summary.ShouldBe("Налаштувати експорт звітів у CSV");
        loaded.Description.ShouldBe("Large files only");
        loaded.Components.ShouldBe(["Backend", "api"]);
        loaded.Labels.ShouldBe(["csv", "export"]);
        loaded.CreatedAt.ShouldBe(IssueWorld.At(2, 9));
        loaded.CompletedAt.ShouldBe(IssueWorld.At(3, 15));
        loaded.Resolution.ShouldBe("Done");
        loaded.FinalStatusId.ShouldBe(world.Done);
        loaded.OriginalEstimateMinutes.ShouldBe(120);
        loaded.StoryPoints.ShouldBe(3.5m);
        loaded.TimeSpentMinutes.ShouldBe(90);
        loaded.PrimaryPersonId.ShouldBe(world.Alice);
        loaded.ActiveMinutes.ShouldBe(660);
        loaded.Episodes.ShouldBe(2);
        loaded.Reopened.ShouldBeFalse();
        loaded.ActiveTimeMappingVersion.ShouldBe(1);
        loaded.IsEligible.ShouldBeTrue();
        loaded.IneligibleReason.ShouldBeNull();
        loaded.SnapshotQuality.ShouldBe(SnapshotQuality.Reliable);
        loaded.DeletedInTracker.ShouldBeFalse();
        loaded.ExternalUpdatedAt.ShouldBe(IssueWorld.At(4, 12));
        loaded.LastSyncedAt.ShouldBe(TestData.Now);
        loaded.Url.ShouldBe("https://tracker.example/browse/SCRUM-1");

        loaded.Intervals.Count.ShouldBe(5);
        loaded.Intervals.Select(i => i.Seq).ShouldBe([0, 1, 2, 3, 4]);
        loaded.Intervals.Select(i => i.ProjectStatusId).ShouldBe([world.ToDo, world.InProgress, world.Blocked, world.InProgress, world.Done]);
        loaded.Intervals.Select(i => i.PersonId).ShouldBe([world.Alice, world.Alice, world.Alice, world.Bob, world.Bob]);
        loaded.Intervals[0].StartAt.ShouldBe(IssueWorld.At(2, 9));
        loaded.Intervals[0].EndAt.ShouldBe(IssueWorld.At(2, 10));
        loaded.Intervals[4].EndAt.ShouldBeNull();

        loaded.Features.ShouldNotBeNull();
        loaded.Features.FeatureVersion.ShouldBe(IssueFeatures.CurrentVersion);
        loaded.Features.IssueType.ShouldBe("bug");
        loaded.Features.Components.ShouldBe(["api", "backend"]);
        loaded.Features.Labels.ShouldBe(["csv", "export"]);
        loaded.Features.Summary.ShouldBe("Налаштувати експорт звітів у CSV");
        loaded.Features.Description.ShouldBe("Large files only");
        loaded.Features.Tokens.ShouldBe(["налаштувати", "експорт", "звітів", "csv", "large", "files", "only"]);
        loaded.Features.StoryPoints.ShouldBe(3.5m);
        loaded.Features.Complexity.ShouldBe(6);
        loaded.Features.ComplexityMappingVersion.ShouldBe(1);
        loaded.Features.BuiltAt.ShouldBe(TestData.Now);
    }

    [DockerFact]
    public async Task Issue_NullsAndEmptyArraysRoundTrip()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        Guid id;
        await using (var db = world.OpenContext())
        {
            var state = world.State() with
            {
                Priority = null,
                ParentKey = null,
                Description = string.Empty,
                Components = [],
                Labels = [],
                Resolution = null,
                OriginalEstimateMinutes = null,
                StoryPoints = null,
                TimeSpentMinutes = null,
                FinalStatusId = null,
                SnapshotQuality = SnapshotQuality.Unknown,
            };
            var issue = Issue.Create(world.ProjectId, state, TestData.Now);
            id = issue.Id;
            db.Issues.Add(issue);
            await db.SaveChangesAsync(Ct);
        }

        await using var reload = world.OpenContext();
        var loaded = await new IssueRepository(reload).GetAsync(id, Ct);

        loaded.ShouldNotBeNull();
        loaded.Priority.ShouldBeNull();
        loaded.ParentExternalKey.ShouldBeNull();
        loaded.Description.ShouldBeEmpty();
        loaded.Components.ShouldBeEmpty();
        loaded.Labels.ShouldBeEmpty();
        loaded.Resolution.ShouldBeNull();
        loaded.StoryPoints.ShouldBeNull();
        loaded.FinalStatusId.ShouldBeNull();
        loaded.CompletedAt.ShouldBeNull();
        loaded.ActiveMinutes.ShouldBeNull();
        loaded.Episodes.ShouldBeNull();
        loaded.ActiveTimeMappingVersion.ShouldBeNull();
        loaded.PrimaryPersonId.ShouldBeNull();
        loaded.IsEligible.ShouldBeFalse();
        loaded.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
        loaded.SnapshotQuality.ShouldBe(SnapshotQuality.Unknown);
        loaded.Features.ShouldBeNull();
        loaded.Intervals.ShouldBeEmpty();
    }

    [DockerFact]
    public async Task EnumValues_AreStoredInSnakeCase()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var reasons = Enum.GetValues<IneligibleReason>();
        var qualities = Enum.GetValues<SnapshotQuality>();

        await using (var db = world.OpenContext())
        {
            for (var i = 0; i < Math.Max(reasons.Length, qualities.Length); i++)
            {
                var issue = Issue.Create(world.ProjectId, world.State($"id-{i}", $"SCRUM-{i}") with { SnapshotQuality = qualities[i % qualities.Length] }, TestData.Now);
                db.Issues.Add(issue);
            }

            await db.SaveChangesAsync(Ct);
        }

        // Reasons come from the aggregate itself: one issue for each of three rules of the policy.
        var seen = new HashSet<IneligibleReason>();
        await using (var db = world.OpenContext())
        {
            var inconsistent = world.NewIssue("incons", "SCRUM-901");
            inconsistent.UpdateCurrentState(world.State("incons", "SCRUM-901") with { SnapshotQuality = SnapshotQuality.Inconsistent }, TestData.Now);
            inconsistent.Recalculate(world.Context(), TestData.Now);
            seen.Add(inconsistent.IneligibleReason!.Value);

            var excluded = world.NewIssue("excl", "SCRUM-902");
            excluded.UpdateCurrentState(world.State("excl", "SCRUM-902") with { Resolution = "Duplicate" }, TestData.Now);
            excluded.Recalculate(world.Context(), TestData.Now);
            seen.Add(excluded.IneligibleReason!.Value);

            var notCompleted = Issue.Create(world.ProjectId, world.State("open", "SCRUM-903"), TestData.Now);
            seen.Add(notCompleted.IneligibleReason!.Value);

            db.Issues.AddRange(inconsistent, excluded, notCompleted);
            await db.SaveChangesAsync(Ct);
        }

        seen.ShouldBe([IneligibleReason.SnapshotInconsistent, IneligibleReason.ExcludedResolution, IneligibleReason.NotCompleted], ignoreOrder: true);
        (await Sql.ColumnAsync(world.ConnectionString, "SELECT DISTINCT snapshot_quality FROM planner.issue ORDER BY 1"))
            .ShouldBe(["inconsistent", "reconstructed", "reliable", "unknown"]);
        (await Sql.ColumnAsync(world.ConnectionString, "SELECT DISTINCT ineligible_reason FROM planner.issue WHERE ineligible_reason IS NOT NULL ORDER BY 1"))
            .ShouldBe(["excluded_resolution", "not_completed", "snapshot_inconsistent"]);
    }

    [DockerFact]
    public async Task GetByExternalId_ReturnsTheIssueOfThatProjectOnly()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await world.SaveNewIssueAsync();

        await using var db = world.OpenContext();
        var repository = new IssueRepository(db);

        (await repository.GetByExternalIdAsync(world.ProjectId, "10001", Ct)).ShouldNotBeNull().Intervals.Count.ShouldBe(5);
        (await repository.GetByExternalIdAsync(world.ProjectId, "99999", Ct)).ShouldBeNull();
        (await repository.GetByExternalIdAsync(Guid.NewGuid(), "10001", Ct)).ShouldBeNull();
        (await repository.GetAsync(Guid.NewGuid(), Ct)).ShouldBeNull();
    }

    [DockerFact]
    public async Task Intervals_AreLoadedInTheOrderOfTheirSequenceNumber()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        await using var db = world.OpenContext();
        var loaded = await new IssueRepository(db).GetByExternalIdAsync(world.ProjectId, "10001", Ct);

        loaded!.Intervals.Select(i => i.Id).ShouldBe(saved.Intervals.Select(i => i.Id));
    }

    [DockerFact]
    public async Task ReplaceTimeline_Twice_DoesNotViolateTheUniqueSequence()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        for (var round = 0; round < 3; round++)
        {
            await using var db = world.OpenContext();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var issue = await new IssueRepository(db).GetAsync(saved.Id, Ct);

            // The same sequence numbers 0..n are issued again, with a different number of intervals each time.
            issue!.ReplaceTimeline(TimelineBuilder.Build(
                IssueWorld.At(2, 9),
                world.ToDo,
                world.Alice,
                [new(IssueWorld.At(2, 10 + round), world.InProgress), new(IssueWorld.At(3, 12), world.Done)],
                round == 1 ? [new(IssueWorld.At(2, 15), world.Bob)] : []));
            issue.Recalculate(world.Context(), TestData.Now);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var check = world.OpenContext();
        var final = await new IssueRepository(check).GetAsync(saved.Id, Ct);
        final!.Intervals.Select(i => i.Seq).ShouldBe([0, 1, 2]);
        final.Intervals[1].StartAt.ShouldBe(IssueWorld.At(2, 12));
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.status_interval")).ShouldBe(3);
    }

    [DockerFact]
    public async Task ReplaceTimeline_WithoutASurroundingTransaction_IsStillAtomic()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();
        var oldIds = saved.Intervals.Select(i => i.Id.ToString()).Order().ToArray();

        await using var winner = world.OpenContext();
        await using var loser = world.OpenContext();
        var a = await new IssueRepository(winner).GetAsync(saved.Id, Ct);
        var b = await new IssueRepository(loser).GetAsync(saved.Id, Ct);

        a!.UpdateCurrentState(world.State(summary: "Changed by A"), TestData.Now.AddHours(1));
        await winner.SaveChangesAsync(Ct);

        // The save of B fails after the old intervals have been deleted: nothing may be lost.
        b!.UpdateCurrentState(world.State(summary: "Changed by B"), TestData.Now.AddHours(2));
        b.ReplaceTimeline(TimelineBuilder.Build(IssueWorld.At(2, 9), world.ToDo, null, [new(IssueWorld.At(2, 10), world.Done)], []));
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => loser.SaveChangesAsync(Ct));

        (await Sql.ColumnAsync(world.ConnectionString, "SELECT id::text FROM planner.status_interval")).Order().ShouldBe(oldIds);
    }

    [DockerFact]
    public async Task ReplaceTimeline_ReplacesTheRowsEntirely_NotMerges()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();
        var oldIds = saved.Intervals.Select(i => i.Id).ToArray();

        await using (var db = world.OpenContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var issue = await new IssueRepository(db).GetAsync(saved.Id, Ct);
            issue!.ReplaceTimeline(TimelineBuilder.Build(IssueWorld.At(2, 9), world.ToDo, null, [new(IssueWorld.At(2, 10), world.Done)], []));
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        var remaining = await Sql.ColumnAsync(world.ConnectionString, "SELECT id::text FROM planner.status_interval");
        remaining.Count.ShouldBe(2);
        remaining.ShouldNotContain(id => oldIds.Select(old => old.ToString()).Contains(id));
    }

    [DockerFact]
    public async Task ReplaceTimeline_WithAnEmptyTimeline_RemovesTheRows()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            var issue = await new IssueRepository(db).GetAsync(saved.Id, Ct);
            issue!.ReplaceTimeline([]);
            await db.SaveChangesAsync(Ct);
        }

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.status_interval")).ShouldBe(0);
    }

    [DockerFact]
    public async Task ReplaceFeatures_ReplacesTheSnapshotRow()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            var issue = await new IssueRepository(db).GetAsync(saved.Id, Ct);
            issue!.ReplaceFeatures(IssueFeaturesBuilder.Build(
                new CreationSnapshot("Story", ["ui"], ["new"], "Another summary", "Another description"),
                null,
                ComplexityMapping.Empty,
                0,
                TestData.Now.AddDays(1)));
            await db.SaveChangesAsync(Ct);
        }

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_features")).ShouldBe(1);
        await using var check = world.OpenContext();
        var loaded = await new IssueRepository(check).GetAsync(saved.Id, Ct);
        loaded!.Features!.IssueType.ShouldBe("story");
        loaded.Features.Components.ShouldBe(["ui"]);
        loaded.Features.StoryPoints.ShouldBeNull();
        loaded.Features.Complexity.ShouldBeNull();
        loaded.Features.BuiltAt.ShouldBe(TestData.Now.AddDays(1));
    }

    [DockerFact]
    public async Task ApplyComplexity_IsPersisted()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            var issue = await new IssueRepository(db).GetAsync(saved.Id, Ct);
            issue!.ApplyComplexity(ComplexityMapping.Create(ComplexitySource.Manual, TestData.Now, [new ComplexityRule(0, 99999.99m, 9)]), 7);
            await db.SaveChangesAsync(Ct);
        }

        (await Sql.ScalarAsync<short>(world.ConnectionString, "SELECT complexity FROM planner.issue_features")).ShouldBe((short)9);
        (await Sql.ScalarAsync<int>(world.ConnectionString, "SELECT complexity_mapping_version FROM planner.issue_features")).ShouldBe(7);
    }

    [DockerFact]
    public async Task Recalculate_IsPersisted()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            var issue = await new IssueRepository(db).GetAsync(saved.Id, Ct);
            issue!.Recalculate(
                world.Context(mappingVersion: 4) with { Statuses = world.Statuses.ToDictionary(p => p.Key, p => p.Key == world.Blocked ? p.Value with { Role = StatusRole.InWork } : p.Value) },
                TestData.Now);
            await db.SaveChangesAsync(Ct);
        }

        (await Sql.ScalarAsync<int>(world.ConnectionString, "SELECT active_time_mapping_version FROM planner.issue")).ShouldBe(4);
        (await Sql.ScalarAsync<int>(world.ConnectionString, "SELECT active_minutes FROM planner.issue")).ShouldBe(360 + 180 + 300);
        (await Sql.ScalarAsync<short>(world.ConnectionString, "SELECT episodes FROM planner.issue")).ShouldBe((short)1);
    }

    [DockerFact]
    public async Task Update_OfTheSameIssueInTwoContexts_IsAConcurrencyConflict()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        await using var first = world.OpenContext();
        await using var second = world.OpenContext();
        var a = await new IssueRepository(first).GetAsync(saved.Id, Ct);
        var b = await new IssueRepository(second).GetAsync(saved.Id, Ct);

        a!.UpdateCurrentState(world.State(summary: "Changed by A"), TestData.Now.AddHours(1));
        await first.SaveChangesAsync(Ct);

        b!.UpdateCurrentState(world.State(summary: "Changed by B"), TestData.Now.AddHours(2));
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));

        (await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT summary FROM planner.issue")).ShouldBe("Changed by A");
    }

    [DockerFact]
    public async Task MarkDeletedInTracker_KeepsTheRowsAndFlagsTheIssue()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            var issue = await new IssueRepository(db).GetAsync(saved.Id, Ct);
            issue!.MarkDeletedInTracker(TestData.Now.AddDays(1));
            await db.SaveChangesAsync(Ct);
        }

        (await Sql.ScalarAsync<bool>(world.ConnectionString, "SELECT deleted_in_tracker FROM planner.issue")).ShouldBeTrue();
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.status_interval")).ShouldBe(5);
    }

    [DockerFact]
    public async Task SameExternalIdTwiceInOneProject_IsRejected_ButAllowedInAnotherProject()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await world.SaveNewIssueAsync();

        await using (var db = world.OpenContext())
        {
            db.Issues.Add(Issue.Create(world.ProjectId, world.State("10001", "SCRUM-77"), TestData.Now));
            await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        }

        await using (var db = world.OpenContext())
        {
            var user = await TestData.AddUserAsync(db);
            var connection = await TestData.AddConnectionAsync(db, user, "https://other.atlassian.net");
            var other = TestData.NewProject(connection.Id, user, "OTHER", "Other");
            db.Projects.Add(other);
            await db.SaveChangesAsync(Ct);

            db.Issues.Add(Issue.Create(other.Id, world.State("10001", "OTHER-1"), TestData.Now));
            await Should.NotThrowAsync(() => db.SaveChangesAsync(Ct));
        }
    }

    [DockerFact]
    public async Task DeletingTheProject_DeletesIssuesSnapshotsIntervalsAndRawHistory()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();
        await new RawHistoryHelper(world).UpsertAsync(saved.Id);

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_raw_history")).ShouldBe(1);

        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.project WHERE id = @id", ("id", world.ProjectId));

        foreach (var table in new[] { "issue", "issue_features", "status_interval", "issue_raw_history", "project_status" })
        {
            (await Sql.ScalarAsync<long>(world.ConnectionString, $"SELECT count(*) FROM planner.{table}")).ShouldBe(0, table);
        }
    }

    [DockerFact]
    public async Task DeletingAnIssue_DeletesItsSnapshotIntervalsAndRawHistory()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        var saved = await world.SaveNewIssueAsync();
        await new RawHistoryHelper(world).UpsertAsync(saved.Id);

        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.issue WHERE id = @id", ("id", saved.Id));

        foreach (var table in new[] { "issue_features", "status_interval", "issue_raw_history" })
        {
            (await Sql.ScalarAsync<long>(world.ConnectionString, $"SELECT count(*) FROM planner.{table}")).ShouldBe(0, table);
        }
    }

    [DockerFact]
    public async Task DeletingAStatusUsedByAnInterval_IsRefused()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await world.SaveNewIssueAsync();

        var state = await Sql.SqlStateOfAsync(world.ConnectionString, "DELETE FROM planner.project_status WHERE id = @id", ("id", world.InProgress));

        state.ShouldBe("23503");
    }

    [DockerFact]
    public async Task DeletingAnUnusedStatus_IsAllowed()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await using (var db = world.OpenContext())
        {
            var issue = Issue.Create(world.ProjectId, world.State(), TestData.Now);
            issue.ReplaceTimeline([new IntervalDraft(world.ToDo, IssueWorld.At(2, 9), null, null)]);
            db.Issues.Add(issue);
            await db.SaveChangesAsync(Ct);
        }

        var state = await Sql.SqlStateOfAsync(world.ConnectionString, "DELETE FROM planner.project_status WHERE id = @id", ("id", world.Blocked));

        state.ShouldBeNull();
    }

    [DockerFact]
    public async Task DeletingPeople_SetsTheirReferencesToNull_AndKeepsTheIntervals()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await world.SaveNewIssueAsync();

        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.tracker_person");

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue WHERE primary_person_id IS NULL")).ShouldBe(1);
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.status_interval WHERE person_id IS NOT NULL")).ShouldBe(0);
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.status_interval")).ShouldBe(5);
    }

    private sealed class RawHistoryHelper(IssueWorld world)
    {
        public async Task UpsertAsync(Guid issueId)
        {
            await using var db = world.OpenContext();
            await new IssueRawHistoryStore(db).UpsertAsync(issueId, "[]", "test-1", TestData.Now, Ct);
        }
    }
}
