using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

/// <summary>Why the schedule starts nothing for a project that has one.</summary>
public enum SyncSuspensionReason
{
    /// <summary>The tracker rejected the credentials in a run of the schedule: trying again with the same ones is pointless.</summary>
    CredentialsRejected,
}

/// <summary>
/// The schedule of a project. <c>NextRunAt</c> is an estimate: the earliest moment a scheduled run is due (the next incremental one, not
/// before the end of the pause that follows a failed run, or the weekly full one, whichever comes first); the job picks it up at its next
/// tick. It is null when nothing is scheduled (the mode is
/// <c>off</c>, the schedule is switched off on the server, or the project is archived) and while the schedule of the project is suspended,
/// which <c>SuspensionReason</c> then explains. <c>LastSuccessAt</c> and <c>ConsecutiveFailures</c> count every import, whoever started it.
/// </summary>
public sealed record SyncScheduleDto(
    AutoSyncMode AutoSyncMode,
    DateTimeOffset? NextRunAt,
    DateTimeOffset? LastSuccessAt,
    int ConsecutiveFailures,
    SyncSuspensionReason? SuspensionReason = null);

/// <summary>The API spelling of <see cref="AutoSyncMode"/>: in a request and in the audit log.</summary>
public static class AutoSyncModes
{
    public static string Name(AutoSyncMode mode) => mode switch
    {
        AutoSyncMode.Hourly => "hourly",
        AutoSyncMode.Every6h => "every6h",
        AutoSyncMode.Daily => "daily",
        _ => "off",
    };

    public static bool TryParse(string? text, out AutoSyncMode mode)
    {
        foreach (var candidate in Enum.GetValues<AutoSyncMode>())
        {
            if (string.Equals(Name(candidate), text, StringComparison.Ordinal))
            {
                mode = candidate;
                return true;
            }
        }

        mode = default;
        return false;
    }
}

/// <summary>Builds <see cref="SyncScheduleDto"/> from the history of the imports and the options of the server.</summary>
public static class SyncScheduleView
{
    public static SyncScheduleDto Create(ScheduledProject project, ImportHistory history, bool schedulerEnabled, DateTimeOffset now)
    {
        SyncSuspensionReason? suspended = project.Mode != AutoSyncMode.Off && history.CredentialsRejected
            ? SyncSuspensionReason.CredentialsRejected
            : null;

        DateTimeOffset? next = null;
        if (schedulerEnabled && !project.IsArchived && project.Mode != AutoSyncMode.Off && suspended is null)
        {
            next = SyncSchedule.NextFullAt(project.ProjectId, now, history.FullDoneSinceWeekStart);

            // Incremental imports need a completed full one, and none is started before the pause after a failed run is over.
            var from = SyncSchedule.RetryNotBefore(project.Mode, history.LastScheduledFailureAt, history.ConsecutiveFailures) is { } notBefore
                       && notBefore > now
                ? notBefore
                : now;
            if (project.HasFullImport
                && SyncSchedule.IncrementalDueAt(project.Mode, history.LastSuccessQueuedAt, from) is { } incremental
                && incremental < next)
            {
                next = incremental;
            }
        }

        return new SyncScheduleDto(project.Mode, next, history.LastSuccessAt, history.ConsecutiveFailures, suspended);
    }
}
