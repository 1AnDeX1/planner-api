using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Jobs;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

/// <summary>
/// Gives a committed run to the job server and remembers the id of the job. If the job cannot be queued the run is failed at once:
/// a run that is queued but has no job would block every later run of the project.
/// </summary>
public sealed partial class SyncRunDispatcher
{
    private readonly IJobScheduler _scheduler;
    private readonly ISyncRunRepository _runs;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SyncRunDispatcher> _logger;

    public SyncRunDispatcher(
        IJobScheduler scheduler,
        ISyncRunRepository runs,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<SyncRunDispatcher> logger)
    {
        _scheduler = scheduler;
        _runs = runs;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task DispatchAsync(Guid syncRunId, CancellationToken ct)
    {
        string jobId;
        try
        {
            jobId = _scheduler.EnqueueSync(syncRunId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogEnqueueFailed(_logger, ex, syncRunId);
            await UpdateAsync(syncRunId, run => run.Fail(_timeProvider.GetUtcNow(), SyncErrors.UnexpectedCode, "the job could not be queued"), ct);
            return;
        }

        await UpdateAsync(syncRunId, run => run.AttachJob(jobId), ct);
    }

    private async Task UpdateAsync(Guid syncRunId, Action<SyncRun> change, CancellationToken ct)
        => await _unitOfWork.ExecuteAsync(
            async token =>
            {
                if (await _runs.GetAsync(syncRunId, token) is { } run)
                {
                    change(run);
                }

                return Result.Success(Unit.Value);
            },
            ct);

    [LoggerMessage(EventId = 300, Level = LogLevel.Error, Message = "The job of sync run {SyncRunId} could not be queued")]
    private static partial void LogEnqueueFailed(ILogger logger, Exception exception, Guid syncRunId);
}
