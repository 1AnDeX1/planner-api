using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Features.Sync;
using Planner.Domain.Sync;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// Removes finished sync runs (<c>succeeded</c>, <c>failed</c>, <c>cancelled</c>) that ended more than <c>Sync:RunRetentionDays</c> ago
/// (weekly, Sunday 04:00 UTC), but never the 20 most recent runs of a project and never a run that is queued or running.
/// Idempotent, works in batches of 1000, and logs only counts.
/// </summary>
public sealed partial class SyncRunRetentionJob
{
    public const int BatchSize = 1000;
    public const int KeepPerProject = 20;

    private readonly AppDbContext _db;
    private readonly IOptions<SyncOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SyncRunRetentionJob> _logger;

    public SyncRunRetentionJob(
        AppDbContext db,
        IOptions<SyncOptions> options,
        TimeProvider timeProvider,
        ILogger<SyncRunRetentionJob> logger)
    {
        _db = db;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken ct)
    {
        var deleted = await CleanAsync(ct);
        LogCleaned(_logger, deleted);
    }

    /// <summary>Does the work; returns the number of runs removed.</summary>
    public async Task<int> CleanAsync(CancellationToken ct)
    {
        var cutoff = _timeProvider.GetUtcNow() - TimeSpan.FromDays(Math.Max(0, _options.Value.RunRetentionDays));
        var total = 0;

        while (true)
        {
            // "Recent" is by creation, whatever the status: a project that has only old failed runs still keeps its 20 newest.
            // A run is older than the 20 kept ones when at least 20 runs of its project were created after it. (Two runs created at the
            // same microsecond rank alike, so a tie can keep one run more than 20; it can never delete one of the 20 newest.)
            var deleted = await _db.SyncRuns
                .Where(run => (run.Status == SyncStatus.Succeeded || run.Status == SyncStatus.Failed || run.Status == SyncStatus.Cancelled)
                              && (run.FinishedAt ?? run.StartedAt ?? run.CreatedAt) < cutoff
                              && _db.SyncRuns.Count(newer => newer.ProjectId == run.ProjectId && newer.CreatedAt > run.CreatedAt) >= KeepPerProject)
                .OrderBy(run => run.CreatedAt)
                .Take(BatchSize)
                .ExecuteDeleteAsync(ct);

            if (deleted == 0)
            {
                return total;
            }

            total += deleted;
        }
    }

    [LoggerMessage(EventId = 401, Level = LogLevel.Information, Message = "Sync run retention removed {Deleted} run(s)")]
    private static partial void LogCleaned(ILogger logger, int deleted);
}
