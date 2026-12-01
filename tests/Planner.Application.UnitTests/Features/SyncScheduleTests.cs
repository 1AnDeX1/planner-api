using Planner.Application.Common;
using Planner.Application.Features.Audit;
using Planner.Application.Features.Sync;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 18, block 1: which projects the schedule imports, and who may set it.</summary>
[Trait("UC", "UC-09")]
public class SyncScheduleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Tuesday 2026-11-03 10:00 UTC (the clock of <see cref="TrackerWorld"/>): outside the weekly window.</summary>
    private static (TrackerWorld World, Project Project) Scheduled(AutoSyncMode mode = AutoSyncMode.Hourly, bool fullyImported = true)
    {
        var world = new TrackerWorld();
        world.SyncSettings.IncrementalEnabled = true;
        var project = world.AddProject(world.AddConnection());
        if (fullyImported)
        {
            project.CompleteFullSync(world.Time.GetUtcNow(), world.Time.GetUtcNow());
        }

        project.ChangeAutoSyncMode(mode, world.Time.GetUtcNow());
        return (world, project);
    }

    private static SyncRun Succeeded(TrackerWorld world, Project project, SyncKind kind, DateTimeOffset at, Guid? by = null)
    {
        var run = SyncRun.Queue(project.Id, kind, by, at);
        run.Start(at, null);
        run.Succeed(at.AddMinutes(1), null, 1, 0);
        world.SyncRuns.Add(run);
        return run;
    }

    private static SyncRun Failed(TrackerWorld world, Project project, SyncKind kind, DateTimeOffset at, Guid? by = null)
    {
        var run = SyncRun.Queue(project.Id, kind, by, at);
        run.Fail(at.AddMinutes(1), "tracker.unavailable", null);
        world.SyncRuns.Add(run);
        return run;
    }

    // The first Sunday after the world's clock, at the slot of the project.
    private static DateTimeOffset SlotOnSunday(Project project)
        => new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero) + SyncSchedule.FullOffset(project.Id);

    // ---- which projects the incremental job takes

    [Theory]
    [InlineData(AutoSyncMode.Hourly, 58, false)]
    [InlineData(AutoSyncMode.Hourly, 60, true)]
    [InlineData(AutoSyncMode.Every6h, 345, false)]
    [InlineData(AutoSyncMode.Every6h, 360, true)]
    [InlineData(AutoSyncMode.Daily, 1425, false)]
    [InlineData(AutoSyncMode.Daily, 1440, true)]
    public async Task Incremental_IsQueuedWhenTheIntervalSinceTheLastSuccessHasPassed(AutoSyncMode mode, int minutesLater, bool due)
    {
        var (world, project) = Scheduled(mode);
        Succeeded(world, project, SyncKind.Incremental, world.Time.GetUtcNow());
        world.Time.Advance(TimeSpan.FromMinutes(minutesLater));

        var queued = await world.ScheduledSync().StartDueIncrementalAsync(Ct);

        queued.ShouldBe(due ? 1 : 0);
        world.SyncRuns.Items.Count.ShouldBe(due ? 2 : 1);
    }

    [Fact]
    public async Task Incremental_TheQueuedRunIsOfTheSchedule_AndGoesToTheJobServer()
    {
        var (world, project) = Scheduled();

        await world.ScheduledSync().StartDueIncrementalAsync(Ct);

        var run = world.SyncRuns.Items.Single();
        run.ProjectId.ShouldBe(project.Id);
        run.Kind.ShouldBe(SyncKind.Incremental);
        run.Status.ShouldBe(SyncStatus.Queued);
        run.RequestedByUserId.ShouldBeNull();
        world.Scheduler.Enqueued.ShouldBe([run.Id]);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Incremental_TakesOnlyTheScheduledProjectsThatHaveHadAFullImport()
    {
        var (world, scheduled) = Scheduled();
        var off = world.AddProject(world.AddConnection(), key: "OFF");
        off.CompleteFullSync(world.Time.GetUtcNow(), world.Time.GetUtcNow());
        var never = world.AddProject(world.AddConnection(), key: "NEW");
        never.ChangeAutoSyncMode(AutoSyncMode.Hourly, world.Time.GetUtcNow());

        var queued = await world.ScheduledSync().StartDueIncrementalAsync(Ct);

        queued.ShouldBe(1);
        world.SyncRuns.Items.Single().ProjectId.ShouldBe(scheduled.Id);
    }

    [Theory]
    [InlineData(SyncStatus.Queued)]
    [InlineData(SyncStatus.Running)]
    public async Task Incremental_WhileAnImportIsActive_IsSkippedWithoutAnError(SyncStatus active)
    {
        var (world, project) = Scheduled();
        var run = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, world.Time.GetUtcNow());
        if (active == SyncStatus.Running)
        {
            run.Start(world.Time.GetUtcNow(), null);
        }

        world.SyncRuns.Add(run);

        var queued = await world.ScheduledSync().StartDueIncrementalAsync(Ct);

        queued.ShouldBe(0);
        world.SyncRuns.Items.ShouldBe([run]);
        run.Status.ShouldBe(active);
        world.Scheduler.Enqueued.ShouldBeEmpty();
    }

    [Fact]
    public async Task Incremental_AStaleRunOfAUserIsFailed_AndTheScheduleGoesOnAtOnce()
    {
        var (world, project) = Scheduled();
        var lost = SyncRun.Queue(project.Id, SyncKind.Incremental, world.UserId, world.Time.GetUtcNow());
        world.SyncRuns.Add(lost);
        world.Time.Advance(TimeSpan.FromMinutes(world.SyncSettings.StaleRunMinutes + 1));

        var queued = await world.ScheduledSync().StartDueIncrementalAsync(Ct);

        queued.ShouldBe(1);
        lost.ErrorCode.ShouldBe("stale");
    }

    [Fact]
    public async Task Incremental_AStaleRunOfTheScheduleIsAFailure_ThePauseStartsWhenItIsFailed()
    {
        var (world, project) = Scheduled();
        var lost = SyncRun.Queue(project.Id, SyncKind.Incremental, null, world.Time.GetUtcNow());
        world.SyncRuns.Add(lost);
        world.Time.Advance(TimeSpan.FromMinutes(world.SyncSettings.StaleRunMinutes + 1));

        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(0);
        lost.ErrorCode.ShouldBe("stale");

        world.Time.Advance(TimeSpan.FromMinutes(30));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);
    }

    // ---- the pause after a failed run of the schedule

    /// <summary>Ticks every quarter of an hour; every queued run fails at once. Returns the minutes between one failed run and the next.</summary>
    private static async Task<List<int>> PausesAsync(TrackerWorld world, int runs)
    {
        var queuedAt = new List<DateTimeOffset>();
        for (var tick = 0; tick < 2000 && queuedAt.Count < runs; tick++)
        {
            if (await world.ScheduledSync().StartDueIncrementalAsync(Ct) == 1)
            {
                world.SyncRuns.Items[^1].Fail(world.Time.GetUtcNow(), "tracker.unavailable", null);
                queuedAt.Add(world.Time.GetUtcNow());
            }

            world.Time.Advance(TimeSpan.FromMinutes(15));
        }

        return [.. queuedAt.Zip(queuedAt.Skip(1), (first, next) => (int)(next - first).TotalMinutes)];
    }

    [Theory]
    [InlineData(AutoSyncMode.Hourly, new[] { 30, 60, 60, 60 })]
    [InlineData(AutoSyncMode.Every6h, new[] { 30, 60, 120, 240, 360, 360 })]
    [InlineData(AutoSyncMode.Daily, new[] { 30, 60, 120, 240, 480, 960, 1440, 1440 })]
    public async Task AFailingProject_IsTriedAfterLongerAndLongerPauses_NeverLongerThanItsInterval(AutoSyncMode mode, int[] minutes)
    {
        // A Monday, so that the weekly window does not fall into the days the daily project takes.
        var (world, project) = Scheduled(mode);
        world.Time.SetUtcNow(new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero));
        Succeeded(world, project, SyncKind.Full, world.Time.GetUtcNow().AddDays(-2));

        var pauses = await PausesAsync(world, minutes.Length + 1);

        pauses.ShouldBe(minutes);
        project.AutoSyncMode.ShouldBe(mode);
    }

    [Fact]
    public async Task ThePause_EndsExactlyWhenItSays_AndASuccessEndsItsGrowth()
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);
        Succeeded(world, project, SyncKind.Full, world.Time.GetUtcNow().AddDays(-2));
        Failed(world, project, SyncKind.Incremental, world.Time.GetUtcNow().AddHours(-1));
        var second = Failed(world, project, SyncKind.Incremental, world.Time.GetUtcNow());
        var notBefore = second.FinishedAt!.Value.AddHours(1);

        var schedule = await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct);
        schedule.Value.NextRunAt.ShouldBe(notBefore);
        schedule.Value.ConsecutiveFailures.ShouldBe(2);
        schedule.Value.SuspensionReason.ShouldBeNull();

        world.Time.SetUtcNow(notBefore.AddSeconds(-1));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(0);
        world.Time.SetUtcNow(notBefore);
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);

        // After a success the next failure waits half an hour again.
        var retried = world.SyncRuns.Items[^1];
        retried.Start(world.Time.GetUtcNow(), null);
        retried.Succeed(world.Time.GetUtcNow(), null, 0, 0);
        world.Time.Advance(TimeSpan.FromDays(1));
        var next = Failed(world, project, SyncKind.Incremental, world.Time.GetUtcNow());
        var after = await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct);
        after.Value.NextRunAt.ShouldBe(next.FinishedAt!.Value.AddMinutes(30));
    }

    [Fact]
    public async Task FailedImportsOfAUser_CountInTheDoubling_ButStartNoPauseByThemselves()
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);
        Succeeded(world, project, SyncKind.Full, world.Time.GetUtcNow().AddDays(-2));
        Failed(world, project, SyncKind.Incremental, world.Time.GetUtcNow().AddMinutes(-2), by: world.UserId);
        Failed(world, project, SyncKind.Incremental, world.Time.GetUtcNow().AddMinutes(-1), by: world.UserId);

        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);

        // The run of the schedule fails too: the third failure in a row, two hours.
        var own = world.SyncRuns.Items[^1];
        own.Fail(world.Time.GetUtcNow(), "tracker.unavailable", null);
        var schedule = await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct);
        schedule.Value.NextRunAt.ShouldBe(own.FinishedAt!.Value.AddHours(2));
    }

    [Fact]
    public async Task ThePause_DoesNotHoldTheWeeklyImport_WhichRunsAtItsSlot()
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);
        var slot = SlotOnSunday(project);

        // Seven failures in a row, the last one of the schedule an hour before the slot: the incremental import pauses for a day.
        for (var hour = 7; hour >= 1; hour--)
        {
            Failed(world, project, SyncKind.Incremental, slot.AddHours(-hour));
        }

        world.Time.SetUtcNow(slot.AddMinutes(-15));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(0);
        var schedule = await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct);
        schedule.Value.NextRunAt.ShouldBe(slot, "the weekly import comes before the end of the pause");

        world.Time.SetUtcNow(slot);
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(0);
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(1);
        world.SyncRuns.Items[^1].Kind.ShouldBe(SyncKind.Full);
    }

    [Fact]
    public async Task AFailedWeeklyImport_PausesTheIncrementalOne()
    {
        var (world, project) = Scheduled(AutoSyncMode.Hourly);
        var slot = SlotOnSunday(project);
        world.Time.SetUtcNow(slot);
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(1);
        world.SyncRuns.Items[^1].Fail(world.Time.GetUtcNow(), "tracker.unavailable", null);

        world.Time.Advance(TimeSpan.FromMinutes(15));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(0);
        world.Time.Advance(TimeSpan.FromMinutes(15));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task AStaleRunOfTheSchedule_DoesNotKeepTheWeeklyImportWaiting()
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);
        var slot = SlotOnSunday(project);
        var lost = SyncRun.Queue(project.Id, SyncKind.Incremental, null, slot.AddMinutes(-(world.SyncSettings.StaleRunMinutes + 1)));
        world.SyncRuns.Add(lost);
        world.Time.SetUtcNow(slot);

        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(1);
        lost.ErrorCode.ShouldBe("stale");
    }

    // ---- rejected credentials

    private const string Rejected = "tracker.credentials_rejected";

    /// <summary>A daily project whose scheduled run has just been refused by the tracker.</summary>
    private static async Task<(TrackerWorld World, Project Project)> SuspendedAsync(AutoSyncMode mode = AutoSyncMode.Daily)
    {
        var (world, project) = Scheduled(mode);
        Succeeded(world, project, SyncKind.Full, world.Time.GetUtcNow().AddDays(-2));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);
        var run = world.SyncRuns.Items[^1];
        run.Start(world.Time.GetUtcNow(), null);
        run.Fail(world.Time.GetUtcNow(), Rejected, "incremental run stopped after 0 issues");
        world.Time.Advance(TimeSpan.FromMinutes(15));
        return (world, project);
    }

    private static async Task<SyncScheduleDto> ScheduleOfAsync(TrackerWorld world, Project project)
        => (await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct)).Value;

    [Fact]
    public async Task RejectedCredentials_SuspendBothSchedules_AndSayWhy()
    {
        var (world, project) = await SuspendedAsync(AutoSyncMode.Hourly);

        var schedule = await ScheduleOfAsync(world, project);
        schedule.SuspensionReason.ShouldBe(SyncSuspensionReason.CredentialsRejected);
        schedule.NextRunAt.ShouldBeNull();
        schedule.AutoSyncMode.ShouldBe(AutoSyncMode.Hourly);
        schedule.ConsecutiveFailures.ShouldBe(1);

        world.Time.Advance(TimeSpan.FromDays(3));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(0);
        world.Time.SetUtcNow(SlotOnSunday(project).AddDays(7));
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(0);
        world.SyncRuns.Items.Count.ShouldBe(2);
    }

    [Fact]
    public async Task ASuspendedProject_ResumesAfterASuccessfulImportOfAUser_NotAfterAFailedOneOrARecomputation()
    {
        var (world, project) = await SuspendedAsync();
        Failed(world, project, SyncKind.Incremental, world.Time.GetUtcNow(), by: world.UserId);
        world.Time.Advance(TimeSpan.FromMinutes(1));
        Succeeded(world, project, SyncKind.Recompute, world.Time.GetUtcNow(), by: world.UserId);
        (await ScheduleOfAsync(world, project)).SuspensionReason.ShouldBe(SyncSuspensionReason.CredentialsRejected);

        world.Time.Advance(TimeSpan.FromMinutes(1));
        Succeeded(world, project, SyncKind.Incremental, world.Time.GetUtcNow(), by: world.UserId);

        var schedule = await ScheduleOfAsync(world, project);
        schedule.SuspensionReason.ShouldBeNull();
        schedule.NextRunAt.ShouldNotBeNull();
        schedule.ConsecutiveFailures.ShouldBe(0);
        world.Time.Advance(TimeSpan.FromDays(1));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task ASuspendedProject_ResumesAtOnceWhenTheCredentialsOfItsConnectionAreReplaced()
    {
        var (world, project) = await SuspendedAsync();
        var other = world.AddConnection(baseUrl: "https://other.atlassian.net");
        other.ReplaceCredentials("new", world.Time.GetUtcNow());
        (await ScheduleOfAsync(world, project)).SuspensionReason.ShouldBe(SyncSuspensionReason.CredentialsRejected, "another connection");

        world.Connections.Items.Single(connection => connection.Id == project.ConnectionId).ReplaceCredentials("new", world.Time.GetUtcNow());

        var schedule = await ScheduleOfAsync(world, project);
        schedule.SuspensionReason.ShouldBeNull();
        schedule.NextRunAt.ShouldBe(world.Time.GetUtcNow(), "the pause belonged to the old credentials");
        schedule.ConsecutiveFailures.ShouldBe(1, "the count is of the imports since the last success, whatever the credentials");
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);

        // The new ones are refused too: suspended again.
        var run = world.SyncRuns.Items[^1];
        world.Time.Advance(TimeSpan.FromSeconds(1));
        run.Start(world.Time.GetUtcNow(), null);
        run.Fail(world.Time.GetUtcNow(), Rejected, null);
        (await ScheduleOfAsync(world, project)).SuspensionReason.ShouldBe(SyncSuspensionReason.CredentialsRejected);
    }

    [Fact]
    public async Task ARunThatBeganWithTheOldCredentials_AndFailedAfterTheReplacement_DoesNotSuspend()
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);
        Succeeded(world, project, SyncKind.Full, world.Time.GetUtcNow().AddDays(-2));
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);
        var run = world.SyncRuns.Items[^1];
        run.Start(world.Time.GetUtcNow(), null);

        world.Time.Advance(TimeSpan.FromSeconds(10));
        world.Connections.Items.Single().ReplaceCredentials("new", world.Time.GetUtcNow());
        world.Time.Advance(TimeSpan.FromSeconds(10));
        run.Fail(world.Time.GetUtcNow(), Rejected, null);

        (await ScheduleOfAsync(world, project)).SuspensionReason.ShouldBeNull();
        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task OnlyARunOfTheScheduleSuspends_AndAProjectThatIsOffHasNoReason()
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);
        Succeeded(world, project, SyncKind.Full, world.Time.GetUtcNow().AddDays(-2));
        Failed(world, project, SyncKind.Incremental, world.Time.GetUtcNow(), by: world.UserId);
        var manual = SyncRun.Queue(project.Id, SyncKind.Incremental, world.UserId, world.Time.GetUtcNow());
        manual.Fail(world.Time.GetUtcNow(), Rejected, null);
        world.SyncRuns.Add(manual);

        (await ScheduleOfAsync(world, project)).SuspensionReason.ShouldBeNull();

        var (suspendedWorld, off) = await SuspendedAsync();
        off.ChangeAutoSyncMode(AutoSyncMode.Off, suspendedWorld.Time.GetUtcNow());
        var schedule = await ScheduleOfAsync(suspendedWorld, off);
        schedule.SuspensionReason.ShouldBeNull();
        schedule.NextRunAt.ShouldBeNull();
    }

    [Theory]
    [InlineData("tracker.permission_denied")]
    [InlineData("tracker.unavailable")]
    [InlineData("connection.credentials_unreadable")]
    public async Task OtherFailures_PauseButDoNotSuspend(string code)
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);
        Succeeded(world, project, SyncKind.Full, world.Time.GetUtcNow().AddDays(-2));
        var run = SyncRun.Queue(project.Id, SyncKind.Incremental, null, world.Time.GetUtcNow());
        run.Fail(world.Time.GetUtcNow(), code, null);
        world.SyncRuns.Add(run);

        var schedule = await ScheduleOfAsync(world, project);

        schedule.SuspensionReason.ShouldBeNull();
        schedule.NextRunAt.ShouldBe(world.Time.GetUtcNow().AddMinutes(30));
    }

    [Fact]
    public async Task Incremental_ARecomputationIsNotAnImport()
    {
        var (world, project) = Scheduled();
        Succeeded(world, project, SyncKind.Incremental, world.Time.GetUtcNow());
        world.Time.Advance(TimeSpan.FromHours(2));
        Succeeded(world, project, SyncKind.Recompute, world.Time.GetUtcNow());

        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task TheEmergencySwitch_StopsBothSchedules()
    {
        var (world, project) = Scheduled();
        world.SyncSettings.IncrementalEnabled = false;
        world.Time.SetUtcNow(SlotOnSunday(project));

        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(0);
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(0);
        world.SyncRuns.Items.ShouldBeEmpty();
    }

    // ---- the weekly full import

    [Fact]
    public async Task Full_IsQueuedAtTheSlotOfTheProject_OnceAWeek()
    {
        var (world, project) = Scheduled();
        var slot = SlotOnSunday(project);

        world.Time.SetUtcNow(slot.AddSeconds(-1));
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(0);

        world.Time.SetUtcNow(slot);
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(1);
        var run = world.SyncRuns.Items.Single();
        run.Kind.ShouldBe(SyncKind.Full);
        run.RequestedByUserId.ShouldBeNull();

        // Whatever became of it, the schedule does not start a second one this week.
        run.Fail(world.Time.GetUtcNow(), "tracker.unavailable", null);
        world.Time.Advance(TimeSpan.FromMinutes(15));
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(0);

        world.Time.SetUtcNow(slot.AddDays(7));
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task Full_AProjectBusyAtItsSlot_IsTakenAtALaterTickOfTheWindow()
    {
        var (world, project) = Scheduled();
        var slot = SlotOnSunday(project);
        world.Time.SetUtcNow(slot);
        var busy = SyncRun.Queue(project.Id, SyncKind.Incremental, null, slot);
        busy.Start(slot, null);
        world.SyncRuns.Add(busy);

        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(0);

        busy.Succeed(slot.AddMinutes(5), null, 0, 0);
        world.Time.SetUtcNow(slot.AddMinutes(15));
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task Full_ASuccessfulFullImportOfTheWeek_CountsWhoeverStartedIt_AFailedManualOneDoesNot()
    {
        var (world, done) = Scheduled();
        var failed = world.AddProject(world.AddConnection(), key: "TWO");
        failed.ChangeAutoSyncMode(AutoSyncMode.Daily, world.Time.GetUtcNow());
        var sunday = new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero);
        Succeeded(world, done, SyncKind.Full, sunday, by: world.UserId);
        Failed(world, failed, SyncKind.Full, sunday, by: world.UserId);
        world.Time.SetUtcNow(sunday.AddHours(4));

        var queued = await world.ScheduledSync().StartDueFullAsync(Ct);

        // The project without any full import gets its first one from this job.
        queued.ShouldBe(1);
        world.SyncRuns.Items.Single(run => run.Status == SyncStatus.Queued).ProjectId.ShouldBe(failed.Id);
    }

    [Fact]
    public async Task Incremental_LeavesAProjectWhoseWeeklyFullIsDueToThatJob()
    {
        var (world, project) = Scheduled();
        world.Time.SetUtcNow(SlotOnSunday(project));

        (await world.ScheduledSync().StartDueIncrementalAsync(Ct)).ShouldBe(0);
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(1);
    }

    [Fact]
    public async Task Full_OutsideTheWindow_OrForAProjectWithoutASchedule_IsNotQueued()
    {
        var (world, project) = Scheduled();
        world.Time.SetUtcNow(new DateTimeOffset(2026, 11, 8, 6, 0, 0, TimeSpan.Zero));
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(0);

        project.ChangeAutoSyncMode(AutoSyncMode.Off, world.Time.GetUtcNow());
        world.Time.SetUtcNow(SlotOnSunday(project).AddDays(7));
        (await world.ScheduledSync().StartDueFullAsync(Ct)).ShouldBe(0);
        world.SyncRuns.Items.ShouldBeEmpty();
    }

    // ---- reading the schedule

    [Fact]
    public async Task Get_SaysTheModeTheNextRunTheLastSuccessAndTheFailuresSinceIt()
    {
        var (world, project) = Scheduled(AutoSyncMode.Every6h);
        var start = world.Time.GetUtcNow();
        Failed(world, project, SyncKind.Full, start.AddHours(-2));
        var success = Succeeded(world, project, SyncKind.Incremental, start);
        Failed(world, project, SyncKind.Incremental, start.AddMinutes(10));
        Failed(world, project, SyncKind.Full, start.AddMinutes(20), by: world.UserId);
        Failed(world, project, SyncKind.Recompute, start.AddMinutes(30));
        var cancelled = SyncRun.Queue(project.Id, SyncKind.Incremental, null, start.AddMinutes(40));
        cancelled.Cancel(start.AddMinutes(41));
        world.SyncRuns.Add(cancelled);
        world.Time.Advance(TimeSpan.FromHours(1));

        var result = await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct);

        result.Value.ShouldBe(new SyncScheduleDto(
            AutoSyncMode.Every6h,
            start.AddHours(6) - SyncSchedule.Tolerance,
            success.FinishedAt,
            2));
    }

    [Fact]
    public async Task Get_TheWeeklyImportIsTheNextRunWhenItComesFirst_AndTheOnlyOneBeforeAFullImport()
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);
        var saturday = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
        Succeeded(world, project, SyncKind.Incremental, saturday);
        world.Time.SetUtcNow(saturday);

        var next = await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct);
        next.Value.NextRunAt.ShouldBe(SlotOnSunday(project));

        var (fresh, never) = Scheduled(AutoSyncMode.Hourly, fullyImported: false);
        var first = await fresh.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(never.Id), Ct);
        first.Value.NextRunAt.ShouldBe(SlotOnSunday(never));
        first.Value.LastSuccessAt.ShouldBeNull();
        first.Value.ConsecutiveFailures.ShouldBe(0);
    }

    [Theory]
    [InlineData(AutoSyncMode.Off, true)]
    [InlineData(AutoSyncMode.Hourly, false)]
    public async Task Get_NothingScheduled_HasNoNextRun(AutoSyncMode mode, bool enabled)
    {
        var (world, project) = Scheduled(mode);
        world.SyncSettings.IncrementalEnabled = enabled;

        var result = await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct);

        result.Value.AutoSyncMode.ShouldBe(mode);
        result.Value.NextRunAt.ShouldBeNull();
    }

    // ---- setting it

    [Theory]
    [InlineData("hourly", AutoSyncMode.Hourly)]
    [InlineData("every6h", AutoSyncMode.Every6h)]
    [InlineData("daily", AutoSyncMode.Daily)]
    public async Task Update_TeamLead_SetsTheModeAndRecordsItInTheJournalOfTheProject(string text, AutoSyncMode mode)
    {
        var (world, project) = Scheduled(AutoSyncMode.Off);
        var index = project.IndexVersion;

        var result = await world.UpdateSyncSchedule().HandleAsync(new UpdateSyncScheduleCommand(project.Id, text), Ct);

        result.Value.AutoSyncMode.ShouldBe(mode);
        result.Value.NextRunAt.ShouldNotBeNull();
        project.AutoSyncMode.ShouldBe(mode);
        project.IndexVersion.ShouldBe(index);

        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.SyncScheduleChanged);
        record.ProjectId.ShouldBe(project.Id);
        record.Details!["from"].ShouldBe("off");
        record.Details!["to"].ShouldBe(text);
        AuditVisibility.ProjectActions.ShouldContain(record.Action);

        // Nothing is started by the change itself.
        world.SyncRuns.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Update_TheSameMode_IsNotRecorded()
    {
        var (world, project) = Scheduled(AutoSyncMode.Daily);

        var result = await world.UpdateSyncSchedule().HandleAsync(new UpdateSyncScheduleCommand(project.Id, "daily"), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.Audit.Records.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null, "required")]
    [InlineData("", "required")]
    [InlineData("every_6h", "invalid")]
    [InlineData("Hourly", "invalid")]
    [InlineData("weekly", "invalid")]
    public void Validator_RejectsAMissingOrUnknownMode(string? mode, string code)
    {
        var result = new UpdateSyncScheduleValidator().Validate(new UpdateSyncScheduleCommand(Guid.NewGuid(), mode));

        result.Errors.Select(error => (error.PropertyName, error.ErrorCode)).ShouldBe([("AutoSyncMode", code)]);
    }

    [Fact]
    public async Task BothUseCases_Developer_IsForbidden_AndAStrangerSeesNoProject()
    {
        var world = new TrackerWorld();
        var lead = Guid.NewGuid();
        var member = world.AddProject(world.AddConnection(), author: lead);
        member.AddMember(world.UserId, ProjectRole.Developer, lead, world.Time.GetUtcNow());
        var foreign = world.AddProject(world.AddConnection(), author: lead, key: "OTHER");

        foreach (var (project, code, type) in new[]
                 {
                     (member, "project.team_lead_required", ErrorType.Forbidden),
                     (foreign, "project.not_found", ErrorType.NotFound),
                 })
        {
            var read = await world.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(project.Id), Ct);
            var write = await world.UpdateSyncSchedule().HandleAsync(new UpdateSyncScheduleCommand(project.Id, "daily"), Ct);

            read.Error!.Code.ShouldBe(code);
            read.Error.Type.ShouldBe(type);
            write.Error!.Code.ShouldBe(code);
            write.Error.Type.ShouldBe(type);
            project.AutoSyncMode.ShouldBe(AutoSyncMode.Off);
        }

        world.Audit.Records.ShouldBeEmpty();
    }
}
