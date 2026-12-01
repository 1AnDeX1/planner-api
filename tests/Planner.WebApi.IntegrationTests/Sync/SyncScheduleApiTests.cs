using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Projects;
using Planner.Domain.Sync;
using Planner.Infrastructure.BackgroundJobs;
using Planner.WebApi.IntegrationTests.Forecasting;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>The application with the schedule switched on and a clock the test moves.</summary>
public sealed class ScheduleApiFactory : SyncApiFactory
{
    public SettableTimeProvider Time { get; } = new();

    protected override IReadOnlyDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["Sync:IncrementalEnabled"] = "true",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
        });
    }
}

/// <summary>
/// Plan 18, block 1: the schedule of a project over HTTP and the recurring jobs over PostgreSQL. The jobs are run by the test (no job
/// server); the runs they queue execute inline. Every test makes a project of its own and switches the other schedules off, because the
/// jobs look at every project of the database. Users are registered at the real time (their tokens are checked against it); then the clock
/// of the application is put on a Wednesday, away from the weekly window, and moved by the test.
/// </summary>
[Trait("UC", "UC-09")]
public class SyncScheduleApiTests : IClassFixture<ScheduleApiFactory>
{
    private static readonly DateTimeOffset Wednesday = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly ScheduleApiFactory _factory;

    public SyncScheduleApiTests(ScheduleApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<SyncWorld> SetUpAsync(string? trackerToken = null)
    {
        _factory.ResetScenario();
        _factory.Time.Set(null);
        var world = await SyncWorld.SetUpAsync(_factory, "SMALL", trackerToken: trackerToken);
        await _factory.QueryAsync(db => db.Database.ExecuteSqlAsync($"UPDATE planner.project SET auto_sync_mode = 'off'", Ct));
        _factory.Time.Set(Wednesday);
        return world;
    }

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    private void Advance(TimeSpan by) => _factory.Time.Set(Now + by);

    private async Task IncrementalTickAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IncrementalSyncJob>().RunAsync(Ct);
    }

    private async Task WeeklyTickAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WeeklyFullSyncJob>().RunAsync(Ct);
    }

    private Task<List<SyncRun>> RunsAsync(Guid projectId)
        => _factory.QueryAsync(db => db.SyncRuns.AsNoTracking().Where(run => run.ProjectId == projectId).OrderBy(run => run.CreatedAt).ToListAsync(Ct));

    private static async Task<HttpResponseMessage> SetModeAsync(SyncWorld world, object? body, string? token = null)
        => await world.SendAsync(HttpMethod.Put, "/sync-schedule", body, token);

    private static async Task ScheduleAsync(SyncWorld world, string mode)
        => (await SetModeAsync(world, new { autoSyncMode = mode })).StatusCode.ShouldBe(HttpStatusCode.OK);

    private static DateTimeOffset? NextRunOf(JsonDocument schedule)
        => schedule.RootElement.GetProperty("nextRunAt") is { ValueKind: JsonValueKind.String } next ? next.GetDateTimeOffset() : null;

    private static string? SuspensionOf(JsonDocument schedule) => schedule.RootElement.GetProperty("suspensionReason").GetString();

    /// <summary>A full import two days ago, then the schedule: an incremental import is due.</summary>
    private async Task ImportedAndScheduledAsync(SyncWorld world, string mode)
    {
        await world.StartSyncAcceptedAsync("full");
        Advance(TimeSpan.FromDays(2));
        await ScheduleAsync(world, mode);
    }

    [DockerFact]
    public async Task TheSchedule_IsOffByDefault_ATeamLeadSetsIt_AndTheChangeIsInTheJournal()
    {
        var world = await SetUpAsync();

        using (var initial = await world.GetJsonAsync("/sync-schedule"))
        {
            initial.RootElement.GetProperty("autoSyncMode").GetString().ShouldBe("off");
            NextRunOf(initial).ShouldBeNull();
            SuspensionOf(initial).ShouldBeNull();
            initial.RootElement.GetProperty("lastSuccessAt").ValueKind.ShouldBe(JsonValueKind.Null);
            initial.RootElement.GetProperty("consecutiveFailures").GetInt32().ShouldBe(0);
        }

        var response = await SetModeAsync(world, new { autoSyncMode = "every6h" });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using (var changed = await response.ReadJsonAsync())
        {
            changed.RootElement.GetProperty("autoSyncMode").GetString().ShouldBe("every6h");
            NextRunOf(changed).ShouldNotBeNull();
        }

        (await _factory.QueryAsync(db => db.Projects.Where(p => p.Id == world.ProjectId).Select(p => p.AutoSyncMode).SingleAsync(Ct)))
            .ShouldBe(AutoSyncMode.Every6h);

        using var journal = await world.GetJsonAsync("/audit?action=sync.schedule_changed");
        var entry = journal.RootElement.GetProperty("items").EnumerateArray().Single();
        entry.GetProperty("actor").GetProperty("userId").GetGuid().ShouldBe(world.User.UserId);
        entry.GetProperty("details").GetProperty("from").GetString().ShouldBe("off");
        entry.GetProperty("details").GetProperty("to").GetString().ShouldBe("every6h");

        // Nothing was started by the change.
        (await RunsAsync(world.ProjectId)).ShouldBeEmpty();
    }

    [DockerFact]
    public async Task TheSchedule_IsForTheTeamLeadOnly_AndAWrongModeIsRefused()
    {
        var world = await SetUpAsync();
        _factory.Time.Set(null);
        var developer = await SyncWorld.AddMemberAsync(_factory, world, ProjectRole.Developer);
        var stranger = await world.Client.RegisterAsync();

        (await world.SendAsync(HttpMethod.Get, "/sync-schedule", token: developer.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SetModeAsync(world, new { autoSyncMode = "daily" }, developer.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world.SendAsync(HttpMethod.Get, "/sync-schedule", token: stranger.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await SetModeAsync(world, new { autoSyncMode = "daily" }, stranger.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        foreach (var (body, code) in new (object, string)[] { (new { autoSyncMode = "weekly" }, "invalid"), (new { }, "required") })
        {
            var refused = await SetModeAsync(world, body);
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            using var problem = await refused.ReadJsonAsync();
            problem.RootElement.GetProperty("errors").GetProperty("autoSyncMode")[0].GetString().ShouldBe(code);
        }

        (await _factory.QueryAsync(db => db.Projects.Where(p => p.Id == world.ProjectId).Select(p => p.AutoSyncMode).SingleAsync(Ct)))
            .ShouldBe(AutoSyncMode.Off);
    }

    [DockerFact]
    public async Task TheIncrementalJob_ImportsAScheduledProjectWhenItsTimeHasCome_AndRepeatingChangesNothing()
    {
        var world = await SetUpAsync();
        await world.StartSyncAcceptedAsync("full");
        var imported = await SnapshotAsync(world.ProjectId);

        // Without a schedule: nothing, however old the last import is.
        Advance(TimeSpan.FromDays(2));
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId)).Count.ShouldBe(1);

        await ScheduleAsync(world, "hourly");
        await IncrementalTickAsync();

        var runs = await RunsAsync(world.ProjectId);
        runs.Count.ShouldBe(2);
        var scheduled = runs[^1];
        scheduled.Kind.ShouldBe(SyncKind.Incremental);
        scheduled.Status.ShouldBe(SyncStatus.Succeeded);
        scheduled.RequestedByUserId.ShouldBeNull();

        // Not due again yet; due an interval later; importing the same issues again changes none of them.
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId)).Count.ShouldBe(2);

        Advance(TimeSpan.FromHours(1));
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId)).Count.ShouldBe(3);
        (await SnapshotAsync(world.ProjectId)).ShouldBe(imported);

        using var schedule = await world.GetJsonAsync("/sync-schedule");
        schedule.RootElement.GetProperty("lastSuccessAt").ValueKind.ShouldBe(JsonValueKind.String);
        schedule.RootElement.GetProperty("consecutiveFailures").GetInt32().ShouldBe(0);

        using var list = await world.GetJsonAsync("/sync-runs");
        list.RootElement.GetProperty("items").EnumerateArray().Count(item => item.GetProperty("requestedBy").GetString() == "schedule").ShouldBe(2);
    }

    [DockerFact]
    public async Task TheIncrementalJob_WhileAnImportIsRunning_SkipsTheProject()
    {
        var world = await SetUpAsync();
        await ImportedAndScheduledAsync(world, "daily");
        _factory.Scheduler.Manual = true;
        var running = await world.StartSyncAcceptedAsync("incremental");

        await IncrementalTickAsync();

        var runs = await RunsAsync(world.ProjectId);
        runs.Count.ShouldBe(2);
        runs.Single(run => run.Id == running).Status.ShouldBe(SyncStatus.Queued);
        _factory.Scheduler.Pending.Single().ShouldBe(running);
        await _factory.Scheduler.RunPendingAsync();
    }

    [DockerFact]
    public async Task AfterAFailedScheduledRun_TheNextOneWaitsLongerEachTime_AndASuccessEndsIt()
    {
        var world = await SetUpAsync();
        await ImportedAndScheduledAsync(world, "daily");
        _factory.Adapter.ListingFailure = TrackerErrors.Unavailable();

        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId))[^1].ErrorCode.ShouldBe("tracker.unavailable");

        // One failure: half an hour.
        using (var schedule = await world.GetJsonAsync("/sync-schedule"))
        {
            NextRunOf(schedule).ShouldBe(Wednesday.AddDays(2).AddMinutes(30));
            schedule.RootElement.GetProperty("consecutiveFailures").GetInt32().ShouldBe(1);
            SuspensionOf(schedule).ShouldBeNull();
        }

        Advance(TimeSpan.FromMinutes(29));
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId)).Count.ShouldBe(2);

        Advance(TimeSpan.FromMinutes(1));
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId)).Count.ShouldBe(3);

        // Two failures: an hour.
        using (var schedule = await world.GetJsonAsync("/sync-schedule"))
        {
            NextRunOf(schedule).ShouldBe(Now.AddHours(1));
            schedule.RootElement.GetProperty("consecutiveFailures").GetInt32().ShouldBe(2);
            schedule.RootElement.GetProperty("autoSyncMode").GetString().ShouldBe("daily");
        }

        _factory.Adapter.ListingFailure = null;
        Advance(TimeSpan.FromMinutes(59));
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId)).Count.ShouldBe(3);

        Advance(TimeSpan.FromMinutes(1));
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId))[^1].Status.ShouldBe(SyncStatus.Succeeded);
        using var after = await world.GetJsonAsync("/sync-schedule");
        after.RootElement.GetProperty("consecutiveFailures").GetInt32().ShouldBe(0);
    }

    [DockerFact]
    public async Task RejectedCredentials_SuspendTheSchedule_UntilTheyAreReplaced()
    {
        var world = await SetUpAsync("the-token-of-the-demo-tracker");
        await ImportedAndScheduledAsync(world, "hourly");
        _factory.Adapter.ListingFailure = TrackerErrors.CredentialsRejected();
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId))[^1].ErrorCode.ShouldBe("tracker.credentials_rejected");

        using (var suspended = await world.GetJsonAsync("/sync-schedule"))
        {
            SuspensionOf(suspended).ShouldBe("credentialsRejected");
            NextRunOf(suspended).ShouldBeNull();
            suspended.RootElement.GetProperty("autoSyncMode").GetString().ShouldBe("hourly");
        }

        // Days later and in the weekly window: still nothing.
        Advance(TimeSpan.FromDays(3));
        await IncrementalTickAsync();
        _factory.Time.Set(new DateTimeOffset(2026, 12, 13, 5, 45, 0, TimeSpan.Zero));
        await WeeklyTickAsync();
        (await RunsAsync(world.ProjectId)).Count.ShouldBe(2);

        _factory.Time.Set(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero));
        _factory.Adapter.ListingFailure = null;
        var replaced = await SyncWorld.SendAsync(
            world.Client,
            HttpMethod.Put,
            $"/api/v1/connections/{world.ConnectionId}/credentials",
            world.Token,
            new { credentials = new { email = "ann@example.com", token = "a-new-token" } });
        replaced.StatusCode.ShouldBe(HttpStatusCode.OK, await replaced.Content.ReadAsStringAsync(Ct));

        (await _factory.QueryAsync(db => db.TrackerConnections.Where(c => c.Id == world.ConnectionId).Select(c => c.CredentialsUpdatedAt).SingleAsync(Ct)))
            .ShouldBe(Now);
        using (var resumed = await world.GetJsonAsync("/sync-schedule"))
        {
            SuspensionOf(resumed).ShouldBeNull();
            NextRunOf(resumed).ShouldBe(Now);
        }

        Advance(TimeSpan.FromMinutes(15));
        await IncrementalTickAsync();
        var last = (await RunsAsync(world.ProjectId))[^1];
        last.Status.ShouldBe(SyncStatus.Succeeded);
        last.RequestedByUserId.ShouldBeNull();
    }

    [DockerFact]
    public async Task RejectedCredentials_SuspendTheSchedule_UntilAnImportOfAUserSucceeds()
    {
        var world = await SetUpAsync();
        await ImportedAndScheduledAsync(world, "daily");
        _factory.Adapter.ListingFailure = TrackerErrors.CredentialsRejected();
        await IncrementalTickAsync();

        // A manual import that fails changes nothing.
        Advance(TimeSpan.FromMinutes(5));
        await world.StartSyncAcceptedAsync("incremental");
        using (var still = await world.GetJsonAsync("/sync-schedule"))
        {
            SuspensionOf(still).ShouldBe("credentialsRejected");
            still.RootElement.GetProperty("consecutiveFailures").GetInt32().ShouldBe(2);
        }

        _factory.Adapter.ListingFailure = null;
        Advance(TimeSpan.FromMinutes(5));
        await world.StartSyncAcceptedAsync("incremental");

        using var resumed = await world.GetJsonAsync("/sync-schedule");
        SuspensionOf(resumed).ShouldBeNull();
        NextRunOf(resumed).ShouldNotBeNull();
        Advance(TimeSpan.FromDays(1));
        await IncrementalTickAsync();
        (await RunsAsync(world.ProjectId)).Count.ShouldBe(5);
    }

    [DockerFact]
    public async Task ChangingTheScheduleWhileAnImportRuns_DoesNotFailTheImport()
    {
        var world = await SetUpAsync();

        // The change arrives between the moment the run has read the project and the moment it writes it.
        var changed = false;
        _factory.Adapter.BeforeFetch = async () =>
        {
            if (!changed)
            {
                changed = true;
                await ScheduleAsync(world, "daily");
            }
        };

        var runId = await world.StartSyncAcceptedAsync("full");

        changed.ShouldBeTrue();
        var run = (await RunsAsync(world.ProjectId)).Single(r => r.Id == runId);
        run.Error.ShouldBeNull();
        run.Status.ShouldBe(SyncStatus.Succeeded);
        var project = await _factory.QueryAsync(db => db.Projects.AsNoTracking().SingleAsync(p => p.Id == world.ProjectId, Ct));
        project.AutoSyncMode.ShouldBe(AutoSyncMode.Daily);
        project.LastFullSyncAt.ShouldNotBeNull();
        project.ComplexityMapping.Rules.ShouldNotBeEmpty();
    }

    private Task<string> SnapshotAsync(Guid projectId)
        => _factory.QueryAsync(async db =>
        {
            var issues = await db.Issues.AsNoTracking()
                .Where(issue => issue.ProjectId == projectId)
                .OrderBy(issue => issue.ExternalId)
                .Select(issue => new { issue.ExternalId, issue.ExternalKey, issue.IsEligible, issue.TargetMinutes, issue.CompletedAt })
                .ToListAsync(Ct);
            return JsonSerializer.Serialize(issues);
        });
}
