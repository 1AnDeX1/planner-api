using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

/// <summary>
/// What the two recurring jobs do (plan 18): queue a run, requested by nobody, for every scheduled project that is due. Not a public
/// use case (no endpoint, no authorization), and not one transaction: one per project. <c>Sync:IncrementalEnabled</c> is the emergency
/// switch of <b>both</b> schedules. A project with an active run is skipped, not failed; a run presumed dead is failed first, as when a
/// team lead starts one. After a failed run of the schedule the incremental job waits (<see cref="SyncSchedule.RetryDelay"/>), the weekly
/// one does not; after a run whose credentials the tracker rejected both start nothing until an import succeeds or the credentials are
/// replaced.
/// </summary>
public sealed partial class ScheduledSyncStarter
{
    private readonly ISyncScheduleQueries _schedules;
    private readonly ISyncRunRepository _runs;
    private readonly IUnitOfWork _unitOfWork;
    private readonly SyncRunDispatcher _dispatcher;
    private readonly IOptions<SyncOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ScheduledSyncStarter> _logger;

    public ScheduledSyncStarter(
        ISyncScheduleQueries schedules,
        ISyncRunRepository runs,
        IUnitOfWork unitOfWork,
        SyncRunDispatcher dispatcher,
        IOptions<SyncOptions> options,
        TimeProvider timeProvider,
        ILogger<ScheduledSyncStarter> logger)
    {
        _schedules = schedules;
        _runs = runs;
        _unitOfWork = unitOfWork;
        _dispatcher = dispatcher;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Queues an incremental import for every scheduled project that has had a full one, is due and is not pausing after a failed run of the
    /// schedule. A project whose weekly full import is due is left to that job. Returns how many runs were queued.
    /// </summary>
    public async Task<int> StartDueIncrementalAsync(CancellationToken ct)
        => await StartAsync(
            SyncKind.Incremental,
            (project, history, now) => project.HasFullImport
                                       && !SyncSchedule.IsFullDue(project.ProjectId, now, history.FullDoneSinceWeekStart)
                                       && !(SyncSchedule.RetryNotBefore(project.Mode, history.LastScheduledFailureAt, history.ConsecutiveFailures) > now)
                                       && SyncSchedule.IncrementalDueAt(project.Mode, history.LastSuccessQueuedAt, now) <= now,
            ct);

    /// <summary>Queues the weekly full import for every scheduled project whose slot has come. Returns how many runs were queued.</summary>
    public async Task<int> StartDueFullAsync(CancellationToken ct)
        => await StartAsync(
            SyncKind.Full,
            (project, history, now) => SyncSchedule.IsFullDue(project.ProjectId, now, history.FullDoneSinceWeekStart),
            ct);

    private async Task<int> StartAsync(
        SyncKind kind,
        Func<ScheduledProject, ImportHistory, DateTimeOffset, bool> isDue,
        CancellationToken ct)
    {
        if (!_options.Value.IncrementalEnabled)
        {
            return 0;
        }

        var queued = 0;
        foreach (var project in await _schedules.ListScheduledAsync(ct))
        {
            ct.ThrowIfCancellationRequested();

            var now = _timeProvider.GetUtcNow();
            if (await IsDueNowAsync(project, isDue, now, ct) && await TryQueueAsync(project, kind, isDue, now, ct))
            {
                queued++;
            }
        }

        if (queued > 0)
        {
            LogQueued(_logger, queued, kind);
        }

        return queued;
    }

    // A suspended project is not tried by either job; whether its time has come is the job's own question.
    private async Task<bool> IsDueNowAsync(
        ScheduledProject project,
        Func<ScheduledProject, ImportHistory, DateTimeOffset, bool> isDue,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var history = await _schedules.GetImportHistoryAsync(project.ProjectId, SyncSchedule.WeekStart(now), ct);
        return !history.CredentialsRejected && isDue(project, history, now);
    }

    private async Task<bool> TryQueueAsync(
        ScheduledProject project,
        SyncKind kind,
        Func<ScheduledProject, ImportHistory, DateTimeOffset, bool> isDue,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var projectId = project.ProjectId;
        var added = false;

        // Losing the race for the single active slot is a failed result, and "somebody else is already syncing" is fine.
        var result = await _unitOfWork.ExecuteAsync(
            async token =>
            {
                var stale = await _runs.FailStaleAsync(projectId, now - TimeSpan.FromMinutes(_options.Value.StaleRunMinutes), now, token);

                // A run that has just been failed as stale is a failure like any other: ask again (its pause starts now).
                var stillDue = stale == 0 || await IsDueNowAsync(project, isDue, now, token);
                if (stillDue && !await _runs.HasActiveAsync(projectId, token))
                {
                    var run = SyncRun.Queue(projectId, kind, requestedByUserId: null, now);
                    _runs.Add(run);
                    _unitOfWork.OnCommitted(after => _dispatcher.DispatchAsync(run.Id, after));
                    added = true;
                }

                return Result.Success(Unit.Value);
            },
            ct);

        return result.IsSuccess && added;
    }

    [LoggerMessage(EventId = 317, Level = LogLevel.Information, Message = "The schedule queued {Count} {Kind} runs")]
    private static partial void LogQueued(ILogger logger, int count, SyncKind kind);
}
