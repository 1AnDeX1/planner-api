using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Planner.Domain.Sync;
using Planner.Infrastructure.BackgroundJobs;
using Planner.Infrastructure.Persistence;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>States and failures of a run: one active run per project, a run that fails, a run that died, a job delivered twice.</summary>
[Trait("UC", "UC-01")]
public class SyncRunLifecycleTests : IClassFixture<SyncApiFactory>
{
    private readonly SyncApiFactory _factory;

    public SyncRunLifecycleTests(SyncApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<SyncWorld> SetUpAsync(string key = "SMALL", string host = "https://demo.fake.local")
    {
        _factory.ResetScenario();
        return await SyncWorld.SetUpAsync(_factory, key, host);
    }

    private Task<SyncRun> RunAsync(Guid runId)
        => _factory.QueryAsync(db => db.SyncRuns.AsNoTracking().SingleAsync(run => run.Id == runId, Ct));

    private Task<int> IssueCountAsync(Guid projectId)
        => _factory.QueryAsync(db => db.Issues.CountAsync(issue => issue.ProjectId == projectId, Ct));

    private Task<int> IndexVersionAsync(Guid projectId)
        => _factory.QueryAsync(db => db.Projects.Where(project => project.Id == projectId).Select(project => project.IndexVersion).SingleAsync(Ct));

    private async Task RunJobAsync(Guid runId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SyncJob>().RunAsync(runId, Ct);
    }

    // ---- 7. one active run per project ----------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ASecondRunWhileOneIsActive_IsRefusedWith409_AndTheDatabaseAgrees()
    {
        var world = await SetUpAsync();
        _factory.Scheduler.Manual = true;

        var runId = await world.StartSyncAcceptedAsync("full");

        var second = await world.StartSyncAsync("full");
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using (var problem = await second.ReadJsonAsync())
        {
            problem.RootElement.GetProperty("code").GetString().ShouldBe("sync.already_running");
        }

        // Other kinds are refused as well, and a refusal leaves no trace behind.
        (await world.StartSyncAsync("recompute")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await _factory.QueryAsync(db => db.SyncRuns.CountAsync(run => run.ProjectId == world.ProjectId, Ct))).ShouldBe(1);

        using (var runs = await world.GetJsonAsync("/sync-runs"))
        {
            var item = runs.RootElement.GetProperty("items").EnumerateArray().Single();
            item.GetProperty("id").GetGuid().ShouldBe(runId);
            item.GetProperty("status").GetString().ShouldBe("queued");
            item.GetProperty("startedAt").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
            item.GetProperty("requestedBy").GetString().ShouldBe("user");
        }

        // The rule is the database's own: a second active run cannot be inserted behind the application's back.
        var thrown = await Should.ThrowAsync<DbUpdateException>(() => _factory.QueryAsync(async db =>
        {
            db.SyncRuns.Add(SyncRun.Queue(world.ProjectId, SyncKind.Recompute, null, DateTimeOffset.UtcNow));
            return await db.SaveChangesAsync(Ct);
        }));
        var postgres = thrown.InnerException.ShouldBeOfType<PostgresException>();
        postgres.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        postgres.ConstraintName.ShouldBe("ux_sync_run_active_project");

        // When the run has ended, the next one may start.
        await _factory.Scheduler.RunPendingAsync();
        (await RunAsync(runId)).Status.ShouldBe(SyncStatus.Succeeded);
        _factory.Scheduler.Manual = false;
        await world.StartSyncAcceptedAsync("recompute");
    }

    [DockerFact]
    public async Task ARunningRunBlocksToo()
    {
        var world = await SetUpAsync();
        await InsertRunAsync(world.ProjectId, SyncStatus.Running, startedAgo: TimeSpan.FromMinutes(5));

        var response = await world.StartSyncAsync("full");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ---- 8. a failing tracker -------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ARunThatFailsHalfWay_KeepsTheFirstBatch_AndTheNextRunSucceeds()
    {
        var world = await SetUpAsync("DEMO", "https://flaky.fake.local");
        var indexBefore = await IndexVersionAsync(world.ProjectId);

        // The second request for issues of the flaky tracker fails: the first batch is saved, the run fails.
        var firstRun = await world.StartSyncAcceptedAsync("full");

        var failed = await RunAsync(firstRun);
        failed.Status.ShouldBe(SyncStatus.Failed);
        failed.Error!.ShouldStartWith("tracker.unavailable");
        failed.ErrorCode.ShouldBe("tracker.unavailable");
        failed.FinishedAt.ShouldNotBeNull();
        failed.FetchedCount.ShouldBe(50);
        failed.UpsertedCount.ShouldBe(50);
        (await IssueCountAsync(world.ProjectId)).ShouldBe(50);
        (await IndexVersionAsync(world.ProjectId)).ShouldBeGreaterThan(indexBefore, "what was saved is history now: caches must not outlive it");

        using (var runs = await world.GetJsonAsync("/sync-runs"))
        {
            var item = runs.RootElement.GetProperty("items")[0];
            item.GetProperty("status").GetString().ShouldBe("failed");
            item.GetProperty("errorCode").GetString().ShouldBe("tracker.unavailable");
        }

        // The failure did not leave the run active: it can be repeated, and now it works.
        var secondRun = await world.StartSyncAcceptedAsync("full");

        var succeeded = await RunAsync(secondRun);
        succeeded.Status.ShouldBe(SyncStatus.Succeeded);
        succeeded.Error.ShouldBeNull();
        (await IssueCountAsync(world.ProjectId)).ShouldBe(Truth.Completed("DEMO").Count);
    }

    // ---- 9. a run that died ---------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ARunningRunOlderThanTheLimit_IsFailedAsStale_WhenTheNextRunIsRequested()
    {
        var world = await SetUpAsync();
        _factory.Scheduler.Manual = true;
        var oldRun = await InsertRunAsync(world.ProjectId, SyncStatus.Running, startedAgo: TimeSpan.FromHours(3));

        var newRun = await world.StartSyncAcceptedAsync("full");

        var stale = await RunAsync(oldRun);
        stale.Status.ShouldBe(SyncStatus.Failed);
        stale.ErrorCode.ShouldBe("stale");
        stale.FinishedAt.ShouldNotBeNull();
        (await RunAsync(newRun)).Status.ShouldBe(SyncStatus.Queued);

        using var runs = await world.GetJsonAsync("/sync-runs");
        runs.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == oldRun)
            .GetProperty("errorCode").GetString().ShouldBe("stale");

        await _factory.Scheduler.RunPendingAsync();
    }

    [DockerFact]
    public async Task AQueuedRunWhoseJobWasLost_IsFailedAsStale_AndTheNextSyncGoesThrough()
    {
        var world = await SetUpAsync();

        // The run was committed and the process died before its job was queued: nothing will ever start it.
        var lost = await _factory.QueryAsync(async db =>
        {
            var run = SyncRun.Queue(world.ProjectId, SyncKind.Full, world.User.UserId, DateTimeOffset.UtcNow);
            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlAsync($"UPDATE planner.sync_run SET created_at = now() - interval '3 hours' WHERE id = {run.Id}", Ct);
            return run.Id;
        });
        (await RunAsync(lost)).Status.ShouldBe(SyncStatus.Queued);

        var next = await world.StartSyncAcceptedAsync("full");

        var stale = await RunAsync(lost);
        stale.Status.ShouldBe(SyncStatus.Failed);
        stale.ErrorCode.ShouldBe("stale");
        stale.StartedAt.ShouldBeNull();
        (await RunAsync(next)).Status.ShouldBe(SyncStatus.Succeeded);
        (await IssueCountAsync(world.ProjectId)).ShouldBe(Truth.Completed("SMALL").Count);
    }

    [DockerFact]
    public async Task AQueuedRunThatIsNotOldEnough_StillBlocks()
    {
        var world = await SetUpAsync();
        _factory.Scheduler.Manual = true;
        var waiting = await world.StartSyncAcceptedAsync("full");

        (await world.StartSyncAsync("full")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await RunAsync(waiting)).Status.ShouldBe(SyncStatus.Queued);
        await _factory.Scheduler.RunPendingAsync();
    }

    [DockerFact]
    public async Task ARunningRunThatIsNotOldEnough_IsNotTouched()
    {
        var world = await SetUpAsync();
        var runId = await InsertRunAsync(world.ProjectId, SyncStatus.Running, startedAgo: TimeSpan.FromMinutes(119));

        (await world.StartSyncAsync("full")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await RunAsync(runId)).Status.ShouldBe(SyncStatus.Running);
    }

    [DockerFact]
    public async Task ARunThatWasRunningWhenTheProcessDied_IsExecutedAgain_KeepingItsStartTime()
    {
        var world = await SetUpAsync();
        var runId = await InsertRunAsync(world.ProjectId, SyncStatus.Running, startedAgo: TimeSpan.FromMinutes(10));
        var startedAt = (await RunAsync(runId)).StartedAt;

        await RunJobAsync(runId);

        var run = await RunAsync(runId);
        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.StartedAt.ShouldBe(startedAt);
        (await IssueCountAsync(world.ProjectId)).ShouldBe(Truth.Completed("SMALL").Count);
    }

    // ---- 10. a job delivered twice --------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task TheJobOfAFinishedRun_DoesNothing()
    {
        var world = await SetUpAsync();
        var runId = await world.StartSyncAcceptedAsync("full");
        var finished = await RunAsync(runId);
        finished.Status.ShouldBe(SyncStatus.Succeeded);
        var indexVersion = await IndexVersionAsync(world.ProjectId);
        var issues = await IssueCountAsync(world.ProjectId);
        var runCount = await _factory.QueryAsync(db => db.SyncRuns.CountAsync(run => run.ProjectId == world.ProjectId, Ct));

        await RunJobAsync(runId);
        await RunJobAsync(runId);

        var after = await RunAsync(runId);
        (after.Status, after.StartedAt, after.FinishedAt, after.FetchedCount, after.UpsertedCount, after.EligibleCount, after.IneligibleCount, after.Error)
            .ShouldBe((finished.Status, finished.StartedAt, finished.FinishedAt, finished.FetchedCount, finished.UpsertedCount, finished.EligibleCount, finished.IneligibleCount, finished.Error));
        (await IndexVersionAsync(world.ProjectId)).ShouldBe(indexVersion);
        (await IssueCountAsync(world.ProjectId)).ShouldBe(issues);
        (await _factory.QueryAsync(db => db.SyncRuns.CountAsync(run => run.ProjectId == world.ProjectId, Ct))).ShouldBe(runCount);
    }

    [DockerFact]
    public async Task TheJobOfAFailedRun_DoesNothing()
    {
        var world = await SetUpAsync();
        var runId = await InsertRunAsync(world.ProjectId, SyncStatus.Failed, startedAgo: TimeSpan.FromHours(1));

        await RunJobAsync(runId);

        (await RunAsync(runId)).Status.ShouldBe(SyncStatus.Failed);
        (await IssueCountAsync(world.ProjectId)).ShouldBe(0);
    }

    [DockerFact]
    public async Task TheJobOfARunThatDoesNotExist_DoesNothing()
    {
        await Should.NotThrowAsync(() => RunJobAsync(Guid.NewGuid()));
    }

    // ---- helpers --------------------------------------------------------------------------------------------------------------

    private Task<Guid> InsertRunAsync(Guid projectId, SyncStatus status, TimeSpan startedAgo)
        => _factory.QueryAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var run = SyncRun.Queue(projectId, SyncKind.Full, null, now);
            run.Start(now - startedAgo, null);
            if (status == SyncStatus.Failed)
            {
                run.Fail(now, "sync.unexpected", null);
            }

            db.SyncRuns.Add(run);
            await db.SaveChangesAsync(Ct);
            return run.Id;
        });
}
