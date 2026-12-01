using Planner.Domain.Common;
using Planner.Domain.Sync;

namespace Planner.Domain.UnitTests.Sync;

[Trait("UC", "UC-01")]
public class SyncRunTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddMinutes(5);
    private static readonly DateTimeOffset T2 = T0.AddMinutes(30);

    private static readonly Guid ProjectId = Ids.New();
    private static readonly Guid UserId = Ids.New();

    private static SyncRun Queued(SyncKind kind = SyncKind.Full, Guid? by = null) => SyncRun.Queue(ProjectId, kind, by ?? UserId, T0);

    private static SyncRun Running()
    {
        var run = Queued();
        run.Start(T1, watermarkBefore: null);
        return run;
    }

    [Fact]
    public void Queue_CreatesAQueuedRunThatHasNotStarted()
    {
        var run = Queued(SyncKind.Incremental);

        run.Id.ShouldNotBe(Guid.Empty);
        run.ProjectId.ShouldBe(ProjectId);
        run.Kind.ShouldBe(SyncKind.Incremental);
        run.Status.ShouldBe(SyncStatus.Queued);
        run.RequestedByUserId.ShouldBe(UserId);
        run.CreatedAt.ShouldBe(T0);
        run.StartedAt.ShouldBeNull();
        run.FinishedAt.ShouldBeNull();
        run.IsActive.ShouldBeTrue();
        (run.FetchedCount, run.UpsertedCount, run.EligibleCount, run.IneligibleCount).ShouldBe((0, 0, 0, 0));
    }

    [Fact]
    public void Queue_StoresTheCreationTimeInUtc_AndStartDoesNotChangeIt()
    {
        var local = new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.FromHours(2));

        var run = SyncRun.Queue(ProjectId, SyncKind.Full, UserId, local);
        run.Start(T2, null);

        run.CreatedAt.ShouldBe(local);
        run.CreatedAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void Queue_WithoutUser_MeansTheScheduleAsked()
    {
        SyncRun.Queue(ProjectId, SyncKind.Incremental, null, T0).RequestedByUserId.ShouldBeNull();
    }

    [Fact]
    public void Queue_RejectsAnEmptyProjectAndAnUnknownKind()
    {
        Should.Throw<DomainException>(() => SyncRun.Queue(Guid.Empty, SyncKind.Full, null, T0));
        Should.Throw<DomainException>(() => SyncRun.Queue(ProjectId, (SyncKind)99, null, T0));
    }

    [Fact]
    public void Start_MovesToRunningAndRemembersTheTimeAndTheWatermark()
    {
        var run = Queued();

        run.Start(T1, T0);

        run.Status.ShouldBe(SyncStatus.Running);
        run.StartedAt.ShouldBe(T1);
        run.WatermarkBefore.ShouldBe(T0);
        run.IsActive.ShouldBeTrue();
    }

    [Fact]
    public void Start_OfARunningRun_KeepsTheOriginalStartTime()
    {
        var run = Running();

        run.Start(T2, T0);

        run.Status.ShouldBe(SyncStatus.Running);
        run.StartedAt.ShouldBe(T1);
    }

    [Fact]
    public void ReportProgress_StoresTheTotalsSoFar()
    {
        var run = Running();

        run.ReportProgress(50, 48);
        run.ReportProgress(100, 96);

        run.FetchedCount.ShouldBe(100);
        run.UpsertedCount.ShouldBe(96);
    }

    [Fact]
    public void ReportProgress_RejectsNegativeCounters()
    {
        Should.Throw<DomainException>(() => Running().ReportProgress(-1, 0));
        Should.Throw<DomainException>(() => Running().ReportProgress(0, -1));
    }

    [Fact]
    public void ReportProgress_OfARunThatIsNotRunning_IsRejected()
    {
        Should.Throw<DomainException>(() => Queued().ReportProgress(1, 1));
    }

    [Fact]
    public void Succeed_RecordsTheTotalsAndTheNewWatermark()
    {
        var run = Running();

        run.Succeed(T2, T1, eligibleTotal: 640, ineligibleTotal: 60);

        run.Status.ShouldBe(SyncStatus.Succeeded);
        run.FinishedAt.ShouldBe(T2);
        run.WatermarkAfter.ShouldBe(T1);
        run.EligibleCount.ShouldBe(640);
        run.IneligibleCount.ShouldBe(60);
        run.IsActive.ShouldBeFalse();
        run.Error.ShouldBeNull();
    }

    [Fact]
    public void Succeed_OfAQueuedRun_IsRejected()
    {
        Should.Throw<DomainException>(() => Queued().Succeed(T2, null, 0, 0));
    }

    [Fact]
    public void Fail_ComposesTheErrorFromTheCodeAndTheMessage()
    {
        var run = Running();

        run.Fail(T2, "tracker.unavailable", "full run stopped\nafter 50 issues");

        run.Status.ShouldBe(SyncStatus.Failed);
        run.FinishedAt.ShouldBe(T2);
        run.Error.ShouldBe("tracker.unavailable: full run stopped after 50 issues");
        run.ErrorCode.ShouldBe("tracker.unavailable");
    }

    [Fact]
    public void Fail_WithoutMessage_KeepsOnlyTheCode()
    {
        var run = Queued();

        run.Fail(T2, "stale", null);

        run.Error.ShouldBe("stale");
        run.ErrorCode.ShouldBe("stale");
    }

    [Fact]
    public void Fail_CutsAVeryLongMessage()
    {
        var run = Running();

        run.Fail(T2, "sync.unexpected", new string('x', 2000));

        run.Error!.Length.ShouldBe(SyncRun.MaxErrorLength);
    }

    [Fact]
    public void Fail_NeedsACode()
    {
        Should.Throw<DomainException>(() => Running().Fail(T2, " ", "message"));
    }

    [Fact]
    public void Cancel_MovesAQueuedOrRunningRunToCancelled()
    {
        var queued = Queued();
        queued.Cancel(T2);
        queued.Status.ShouldBe(SyncStatus.Cancelled);
        queued.FinishedAt.ShouldBe(T2);

        var running = Running();
        running.Cancel(T2);
        running.Status.ShouldBe(SyncStatus.Cancelled);
    }

    [Fact]
    public void AttachJob_RemembersTheJobId_InAnyState()
    {
        var run = Running();
        run.Succeed(T2, null, 0, 0);

        run.AttachJob("job-17");

        run.HangfireJobId.ShouldBe("job-17");
        run.Status.ShouldBe(SyncStatus.Succeeded);
    }

    [Fact]
    public void AttachJob_RejectsAnEmptyId()
    {
        Should.Throw<DomainException>(() => Queued().AttachJob(" "));
    }

    public static TheoryData<string> FinalStates => ["succeeded", "failed", "cancelled"];

    private static SyncRun InFinalState(string state)
    {
        var run = Running();
        switch (state)
        {
            case "succeeded":
                run.Succeed(T2, null, 1, 0);
                break;
            case "failed":
                run.Fail(T2, "stale", null);
                break;
            default:
                run.Cancel(T2);
                break;
        }

        return run;
    }

    [Theory]
    [MemberData(nameof(FinalStates))]
    public void AFinishedRun_CannotChangeAnyMore(string state)
    {
        var run = InFinalState(state);
        var status = run.Status;

        Should.Throw<DomainException>(() => run.Start(T2, null));
        Should.Throw<DomainException>(() => run.ReportProgress(1, 1));
        Should.Throw<DomainException>(() => run.Succeed(T2, null, 0, 0));
        Should.Throw<DomainException>(() => run.Fail(T2, "x", null));
        Should.Throw<DomainException>(() => run.Cancel(T2));

        run.Status.ShouldBe(status);
        run.IsActive.ShouldBeFalse();
    }
}
