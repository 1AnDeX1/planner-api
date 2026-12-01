using Planner.Domain.Projects;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>What the schedule needs to know about a project.</summary>
public sealed record ScheduledProject(Guid ProjectId, AutoSyncMode Mode, bool HasFullImport, bool IsArchived);

/// <summary>
/// The imports of a project as the schedule sees them. An <i>import</i> is a <c>full</c> or <c>incremental</c> run (a recomputation never
/// asks the tracker and counts for nothing here).
/// </summary>
/// <param name="LastSuccessQueuedAt">When the latest successful import was queued; the interval is counted from it.</param>
/// <param name="LastSuccessAt">When that import finished.</param>
/// <param name="ConsecutiveFailures">Imports that failed after the latest successful one was queued (all of them when none has succeeded). A cancelled run is not a failure.</param>
/// <param name="FullDoneSinceWeekStart">A full import queued since the given moment was either started by the schedule (whatever became of it) or has succeeded.</param>
/// <param name="LastScheduledFailureAt">
/// When the latest of those failed imports that the schedule started ended. A run that began before the credentials of the connection
/// were last replaced does not count: it failed with other credentials.
/// </param>
/// <param name="CredentialsRejected">One of the failed runs counted for <paramref name="LastScheduledFailureAt"/> failed because the tracker rejected the credentials.</param>
public sealed record ImportHistory(
    DateTimeOffset? LastSuccessQueuedAt,
    DateTimeOffset? LastSuccessAt,
    int ConsecutiveFailures,
    bool FullDoneSinceWeekStart,
    DateTimeOffset? LastScheduledFailureAt = null,
    bool CredentialsRejected = false);

public interface ISyncScheduleQueries
{
    /// <summary>The projects that are not archived and have a schedule (a mode other than <c>off</c>).</summary>
    Task<IReadOnlyList<ScheduledProject>> ListScheduledAsync(CancellationToken ct);

    /// <summary>The schedule of one project, or null when there is no such project.</summary>
    Task<ScheduledProject?> GetAsync(Guid projectId, CancellationToken ct);

    Task<ImportHistory> GetImportHistoryAsync(Guid projectId, DateTimeOffset weekStart, CancellationToken ct);
}
