using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Sync;
using Planner.Domain.Sync;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// The recurring job (<c>Sync:IncrementalCron</c>): queues an incremental run, requested by nobody, for every project that has had a
/// full import and has no active run. Switching <c>Sync:IncrementalEnabled</c> off makes an already registered job do nothing.
/// </summary>
public sealed class IncrementalSyncJob
{
    private readonly AppDbContext _db;
    private readonly ISyncRunRepository _runs;
    private readonly IUnitOfWork _unitOfWork;
    private readonly SyncRunDispatcher _dispatcher;
    private readonly IOptions<SyncOptions> _options;
    private readonly TimeProvider _timeProvider;

    public IncrementalSyncJob(
        AppDbContext db,
        ISyncRunRepository runs,
        IUnitOfWork unitOfWork,
        SyncRunDispatcher dispatcher,
        IOptions<SyncOptions> options,
        TimeProvider timeProvider)
    {
        _db = db;
        _runs = runs;
        _unitOfWork = unitOfWork;
        _dispatcher = dispatcher;
        _options = options;
        _timeProvider = timeProvider;
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken ct)
    {
        if (!_options.Value.IncrementalEnabled)
        {
            return;
        }

        var projectIds = await _db.Projects.AsNoTracking()
            .Where(project => project.LastFullSyncAt != null && project.ArchivedAt == null)
            .Select(project => project.Id)
            .ToListAsync(ct);

        foreach (var projectId in projectIds)
        {
            if (await _runs.HasActiveAsync(projectId, ct))
            {
                continue;
            }

            // Losing the race for the single active slot is a failed result, and "somebody else is already syncing" is fine.
            await _unitOfWork.ExecuteAsync(
                _ =>
                {
                    var run = SyncRun.Queue(projectId, SyncKind.Incremental, requestedByUserId: null, _timeProvider.GetUtcNow());
                    _runs.Add(run);
                    _unitOfWork.OnCommitted(token => _dispatcher.DispatchAsync(run.Id, token));
                    return Task.FromResult(Result.Success(Unit.Value));
                },
                ct);
        }
    }
}
