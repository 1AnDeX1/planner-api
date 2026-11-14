using Planner.Application.Common;
using Planner.Application.Features.Projects;
using Planner.Application.Features.Sync;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Application.UnitTests.Features;

public class SyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TrackerWorld World, Project Project) TeamLeadWorld()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        return (world, project);
    }

    private static (TrackerWorld World, Project Project) DeveloperWorld()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection(), author: Guid.NewGuid());
        project.AddMember(world.UserId, ProjectRole.Developer, project.Members.Single().UserId, world.Time.GetUtcNow());
        return (world, project);
    }

    // ---- StartSync: who may and what is checked ------------------------------------------------------------------------------

    [Fact]
    public async Task StartSync_Developer_IsForbidden()
    {
        var (world, project) = DeveloperWorld();

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.Error!.Code.ShouldBe("project.team_lead_required");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        world.SyncRuns.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task StartSync_Stranger_IsNotFound()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection(), author: Guid.NewGuid());

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task StartSync_NotSignedIn_IsUnauthorized()
    {
        var world = new TrackerWorld(authenticated: false);
        var project = world.AddProject(world.AddConnection(), author: Guid.NewGuid());

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [Theory]
    [InlineData(null, "required")]
    [InlineData("", "required")]
    [InlineData("weekly", "invalid")]
    [InlineData("Full", "invalid")]
    public void Validator_RejectsAMissingOrUnknownKind(string? kind, string code)
    {
        var result = new StartSyncValidator().Validate(new StartSyncCommand(Guid.NewGuid(), kind));

        result.IsValid.ShouldBeFalse();
        result.Errors.Select(error => (error.PropertyName, error.ErrorCode)).ShouldBe([("Kind", code)]);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("incremental")]
    [InlineData("recompute")]
    public void Validator_AcceptsTheThreeKinds(string kind)
    {
        new StartSyncValidator().Validate(new StartSyncCommand(Guid.NewGuid(), kind)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task StartSync_IncrementalBeforeAFullImport_NeedsAFullOne()
    {
        var (world, project) = TeamLeadWorld();

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "incremental"), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        result.Error.FieldErrors!["kind"].ShouldBe(["full_required"]);
        world.SyncRuns.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task StartSync_IncrementalAfterAFullImport_IsQueued()
    {
        var (world, project) = TeamLeadWorld();
        project.CompleteFullSync(world.Time.GetUtcNow(), world.Time.GetUtcNow());

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "incremental"), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.SyncRuns.Items.Single().Kind.ShouldBe(SyncKind.Incremental);
    }

    // ---- StartSync: the run it creates --------------------------------------------------------------------------------------

    [Fact]
    public async Task StartSync_QueuesARunOfTheUserAndAuditsIt()
    {
        var (world, project) = TeamLeadWorld();

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "recompute"), Ct);

        result.IsSuccess.ShouldBeTrue();
        var run = world.SyncRuns.Items.Single();
        result.Value.SyncRunId.ShouldBe(run.Id);
        run.ProjectId.ShouldBe(project.Id);
        run.Kind.ShouldBe(SyncKind.Recompute);
        run.Status.ShouldBe(SyncStatus.Queued);
        run.RequestedByUserId.ShouldBe(world.UserId);

        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.SyncRequested);
        record.ProjectId.ShouldBe(project.Id);
        record.Details!["kind"].ShouldBe("recompute");
    }

    [Fact]
    public async Task StartSync_HandsTheJobOverOnlyAfterTheCommit_AndRemembersItsId()
    {
        var (world, project) = TeamLeadWorld();

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        world.Scheduler.Enqueued.ShouldBeEmpty();
        world.UnitOfWork.PendingCount.ShouldBe(1);

        await world.UnitOfWork.CommitAsync(Ct);

        world.Scheduler.Enqueued.ShouldBe([result.Value.SyncRunId]);
        world.SyncRuns.Items.Single().HangfireJobId.ShouldBe("job-1");
    }

    [Fact]
    public async Task StartSync_WhenTheJobCannotBeQueued_FailsTheRunSoThatItDoesNotBlockTheProject()
    {
        var (world, project) = TeamLeadWorld();
        world.Scheduler.Fails = true;

        await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);
        await world.UnitOfWork.CommitAsync(Ct);

        var run = world.SyncRuns.Items.Single();
        run.Status.ShouldBe(SyncStatus.Failed);
        run.ErrorCode.ShouldBe("sync.unexpected");
        (await world.SyncRuns.HasActiveAsync(project.Id, Ct)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(SyncStatus.Queued)]
    [InlineData(SyncStatus.Running)]
    public async Task StartSync_WhileARunIsActive_IsAConflict(SyncStatus active)
    {
        var (world, project) = TeamLeadWorld();
        var run = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, world.Time.GetUtcNow());
        if (active == SyncStatus.Running)
        {
            run.Start(world.Time.GetUtcNow(), null);
        }

        world.SyncRuns.Add(run);

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.Error!.Code.ShouldBe("sync.already_running");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        world.SyncRuns.Items.Count.ShouldBe(1);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task StartSync_AFinishedRunDoesNotBlock()
    {
        var (world, project) = TeamLeadWorld();
        var run = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, world.Time.GetUtcNow());
        run.Start(world.Time.GetUtcNow(), null);
        run.Succeed(world.Time.GetUtcNow(), null, 1, 0);
        world.SyncRuns.Add(run);

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.SyncRuns.Items.Count.ShouldBe(2);
    }

    [Fact]
    public async Task StartSync_ARunningRunOlderThanTheStaleLimit_IsFailedAsStaleAndReplaced()
    {
        var (world, project) = TeamLeadWorld();
        var now = world.Time.GetUtcNow();
        var old = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, now);
        old.Start(now - TimeSpan.FromMinutes(world.SyncSettings.StaleRunMinutes + 1), null);
        world.SyncRuns.Add(old);

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.IsSuccess.ShouldBeTrue();
        old.Status.ShouldBe(SyncStatus.Failed);
        old.ErrorCode.ShouldBe("stale");
        world.SyncRuns.Items.Count(run => run.Status == SyncStatus.Queued).ShouldBe(1);
    }

    [Fact]
    public async Task StartSync_AQueuedRunThatNeverStartedAndIsOlderThanTheLimit_IsFailedAsStale_AndDoesNotBlockTheProject()
    {
        var (world, project) = TeamLeadWorld();
        var now = world.Time.GetUtcNow();
        var lost = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, now - TimeSpan.FromMinutes(world.SyncSettings.StaleRunMinutes + 1));
        world.SyncRuns.Add(lost);

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.IsSuccess.ShouldBeTrue();
        lost.Status.ShouldBe(SyncStatus.Failed);
        lost.ErrorCode.ShouldBe("stale");
        world.SyncRuns.Items.Count(run => run.Status == SyncStatus.Queued).ShouldBe(1);
    }

    [Fact]
    public async Task StartSync_AQueuedRunYoungerThanTheLimit_IsNotTouched()
    {
        var (world, project) = TeamLeadWorld();
        var now = world.Time.GetUtcNow();
        var waiting = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, now - TimeSpan.FromMinutes(world.SyncSettings.StaleRunMinutes - 1));
        world.SyncRuns.Add(waiting);

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.Error!.Code.ShouldBe("sync.already_running");
        waiting.Status.ShouldBe(SyncStatus.Queued);
    }

    [Fact]
    public async Task StartSync_ARunningRunYoungerThanTheStaleLimit_IsNotTouched()
    {
        var (world, project) = TeamLeadWorld();
        var now = world.Time.GetUtcNow();
        var recent = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, now);
        recent.Start(now - TimeSpan.FromMinutes(world.SyncSettings.StaleRunMinutes - 1), null);
        world.SyncRuns.Add(recent);

        var result = await world.StartSync().HandleAsync(new StartSyncCommand(project.Id, "full"), Ct);

        result.Error!.Code.ShouldBe("sync.already_running");
        recent.Status.ShouldBe(SyncStatus.Running);
    }

    // ---- RequestRecompute ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(SyncStatus.Queued)]
    [InlineData(SyncStatus.Running)]
    public async Task RequestRecompute_WhileARunIsActive_DoesNothing(SyncStatus active)
    {
        var (world, project) = TeamLeadWorld();
        var run = SyncRun.Queue(project.Id, SyncKind.Full, null, world.Time.GetUtcNow());
        if (active == SyncStatus.Running)
        {
            run.Start(world.Time.GetUtcNow(), null);
        }

        world.SyncRuns.Add(run);

        await world.RecomputeRequester().RequestAsync(project.Id, Ct);
        await world.UnitOfWork.CommitAsync(Ct);

        world.SyncRuns.Items.ShouldBe([run]);
        world.Scheduler.Enqueued.ShouldBeEmpty();
    }

    [Fact]
    public async Task RequestRecompute_WithoutAnActiveRun_QueuesARecomputeRunAndHandsItOver()
    {
        var (world, project) = TeamLeadWorld();

        await world.RecomputeRequester().RequestAsync(project.Id, Ct);

        var run = world.SyncRuns.Items.Single();
        run.Kind.ShouldBe(SyncKind.Recompute);
        run.Status.ShouldBe(SyncStatus.Queued);
        run.ProjectId.ShouldBe(project.Id);
        run.RequestedByUserId.ShouldBe(world.UserId);
        world.Scheduler.Enqueued.ShouldBe([run.Id]);
        run.HangfireJobId.ShouldBe("job-1");
    }

    [Fact]
    public async Task RequestRecompute_WithoutASignedInUser_IsARunOfTheSchedule()
    {
        var world = new TrackerWorld(authenticated: false);
        var project = world.AddProject(world.AddConnection(), author: Guid.NewGuid());

        await world.RecomputeRequester().RequestAsync(project.Id, Ct);

        world.SyncRuns.Items.Single().RequestedByUserId.ShouldBeNull();
    }

    [Fact]
    public async Task RequestRecompute_AfterAFinishedRun_QueuesAgain()
    {
        var (world, project) = TeamLeadWorld();
        var done = SyncRun.Queue(project.Id, SyncKind.Recompute, null, world.Time.GetUtcNow());
        done.Start(world.Time.GetUtcNow(), null);
        done.Succeed(world.Time.GetUtcNow(), null, 0, 0);
        world.SyncRuns.Add(done);

        await world.RecomputeRequester().RequestAsync(project.Id, Ct);

        world.SyncRuns.Items.Count.ShouldBe(2);
    }

    // ---- the plan 03 handlers ask for a recomputation -------------------------------------------------------------------------

    [Fact]
    public async Task UpdateStatusMapping_ARoleThatChanged_RequestsARecomputeAfterTheCommit()
    {
        var (world, project) = TeamLeadWorld();
        var codeReview = world.Status(project, "Code Review");

        var result = await world.UpdateStatusMapping().HandleAsync(
            new UpdateStatusMappingCommand(project.Id, [new StatusRoleChange(codeReview.Id, StatusRole.InWork)]),
            Ct);

        result.Value.Changed.ShouldBeTrue();
        world.Recompute.Requests.ShouldBeEmpty();

        await world.UnitOfWork.CommitAsync(Ct);

        world.Recompute.Requests.ShouldBe([project.Id]);
    }

    [Fact]
    public async Task UpdateStatusMapping_ConfirmingARoleWithoutChangingIt_RequestsNothing()
    {
        var (world, project) = TeamLeadWorld();
        var inProgress = world.Status(project, "In Progress");

        var result = await world.UpdateStatusMapping().HandleAsync(
            new UpdateStatusMappingCommand(project.Id, [new StatusRoleChange(inProgress.Id, StatusRole.InWork)]),
            Ct);

        result.Value.Changed.ShouldBeFalse();
        world.UnitOfWork.PendingCount.ShouldBe(0);
        world.Recompute.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task UpdateCalendar_AChangedCalendar_RequestsARecomputeAfterTheCommit()
    {
        var (world, project) = TeamLeadWorld();

        var result = await world.UpdateCalendar().HandleAsync(
            new UpdateCalendarCommand(project.Id, "Europe/Kyiv", [1, 2, 3, 4], [new WorkHoursInput("09:00", "18:00")], []),
            Ct);

        result.IsSuccess.ShouldBeTrue();
        world.Recompute.Requests.ShouldBeEmpty();

        await world.UnitOfWork.CommitAsync(Ct);

        world.Recompute.Requests.ShouldBe([project.Id]);
    }

    [Fact]
    public async Task UpdateCalendar_TheSameCalendar_RequestsNothing()
    {
        var (world, project) = TeamLeadWorld();

        var result = await world.UpdateCalendar().HandleAsync(
            new UpdateCalendarCommand(project.Id, "Europe/Kyiv", [1, 2, 3, 4, 5], [new WorkHoursInput("09:00", "18:00")], []),
            Ct);

        result.IsSuccess.ShouldBeTrue();
        world.UnitOfWork.PendingCount.ShouldBe(0);
    }
}
