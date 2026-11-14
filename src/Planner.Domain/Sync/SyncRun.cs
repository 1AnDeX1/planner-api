using Planner.Domain.Common;

namespace Planner.Domain.Sync;

/// <summary>
/// One import or recomputation of a project (docs/DATABASE.md, 4.15) and the single source of truth about its state.
/// <c>Queued → Running → Succeeded | Failed | Cancelled</c>; a run that is queued may also fail or be cancelled without starting.
/// A finished run never changes again (except that its background job id may still be recorded).
/// </summary>
public sealed class SyncRun : AggregateRoot
{
    public const int MaxErrorLength = 500;

    private SyncRun()
    {
    }

    private SyncRun(Guid id, Guid projectId, SyncKind kind, Guid? requestedByUserId, DateTimeOffset createdAt) : base(id)
    {
        CreatedAt = createdAt.ToUniversalTime();
        ProjectId = projectId;
        Kind = kind;
        Status = SyncStatus.Queued;
        RequestedByUserId = requestedByUserId;
    }

    public Guid ProjectId { get; private set; }

    public SyncKind Kind { get; private set; }

    public SyncStatus Status { get; private set; }

    /// <summary>Null when the run was started by the schedule.</summary>
    public Guid? RequestedByUserId { get; private set; }

    /// <summary>When the run was queued. A run that never starts (its job was lost) is judged by this time.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Null while the run is queued; kept when a run is started again after the process died.</summary>
    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Issues received from the tracker so far.</summary>
    public int FetchedCount { get; private set; }

    /// <summary>Issues written (or recomputed) so far.</summary>
    public int UpsertedCount { get; private set; }

    /// <summary>The totals of the whole project at the end of the run.</summary>
    public int EligibleCount { get; private set; }

    public int IneligibleCount { get; private set; }

    public DateTimeOffset? WatermarkBefore { get; private set; }

    public DateTimeOffset? WatermarkAfter { get; private set; }

    /// <summary><c>"&lt;code&gt;: &lt;short message&gt;"</c>, without secrets and without issue texts.</summary>
    public string? Error { get; private set; }

    public string? HangfireJobId { get; private set; }

    public bool IsActive => Status is SyncStatus.Queued or SyncStatus.Running;

    /// <summary>The code part of <see cref="Error"/>, or null.</summary>
    public string? ErrorCode => Error is null ? null : Error.Split(':', 2)[0];

    public static SyncRun Queue(Guid projectId, SyncKind kind, Guid? requestedByUserId, DateTimeOffset now)
    {
        Guard.NotEmpty(projectId);
        Guard.Against(!Enum.IsDefined(kind), "Unknown kind of a sync run.");

        return new SyncRun(Ids.New(), projectId, kind, requestedByUserId, now);
    }

    /// <summary>Remembers the id of the background job. Allowed in any state: a job may finish before its id is recorded.</summary>
    public void AttachJob(string hangfireJobId)
    {
        HangfireJobId = Guard.NotEmpty(hangfireJobId);
    }

    public void Start(DateTimeOffset now, DateTimeOffset? watermarkBefore)
    {
        Guard.Against(!IsActive, $"A {Status} run cannot be started.");

        Status = SyncStatus.Running;
        StartedAt ??= now.ToUniversalTime();
        WatermarkBefore = watermarkBefore?.ToUniversalTime();
    }

    /// <summary>Records how far the run has come: the totals so far, not increments.</summary>
    public void ReportProgress(int fetched, int upserted)
    {
        Guard.Against(Status != SyncStatus.Running, $"Progress cannot be reported by a {Status} run.");
        Guard.Against(fetched < 0 || upserted < 0, "Counters must not be negative.");

        FetchedCount = fetched;
        UpsertedCount = upserted;
    }

    public void Succeed(DateTimeOffset now, DateTimeOffset? watermarkAfter, int eligibleTotal, int ineligibleTotal)
    {
        Guard.Against(Status != SyncStatus.Running, $"A {Status} run cannot succeed.");
        Guard.Against(eligibleTotal < 0 || ineligibleTotal < 0, "Counters must not be negative.");

        Status = SyncStatus.Succeeded;
        FinishedAt = now.ToUniversalTime();
        WatermarkAfter = watermarkAfter?.ToUniversalTime();
        EligibleCount = eligibleTotal;
        IneligibleCount = ineligibleTotal;
    }

    public void Fail(DateTimeOffset now, string errorCode, string? shortMessage)
    {
        Guard.Against(!IsActive, $"A {Status} run cannot fail.");
        Guard.NotEmpty(errorCode);

        Status = SyncStatus.Failed;
        FinishedAt = now.ToUniversalTime();
        Error = Compose(errorCode, shortMessage);
    }

    public void Cancel(DateTimeOffset now)
    {
        Guard.Against(!IsActive, $"A {Status} run cannot be cancelled.");

        Status = SyncStatus.Cancelled;
        FinishedAt = now.ToUniversalTime();
    }

    private static string Compose(string code, string? message)
    {
        var text = string.IsNullOrWhiteSpace(message)
            ? code.Trim()
            : $"{code.Trim()}: {string.Join(' ', message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}";
        return text.Length <= MaxErrorLength ? text : text[..MaxErrorLength];
    }
}
