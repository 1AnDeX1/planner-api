using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Features.Sync;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// Removes finished sync runs (<c>succeeded</c>, <c>failed</c>, <c>cancelled</c>) that ended more than <c>Sync:RunRetentionDays</c> ago
/// (weekly, Sunday 04:00 UTC), but never the 20 most recent runs of a project and never a run that is queued or running.
/// Idempotent, works in batches of 1000, and logs only counts.
/// </summary>
public sealed partial class SyncRunRetentionJob(
    AppDbContext db,
    IOptions<SyncOptions> options,
    TimeProvider timeProvider,
    ILogger<SyncRunRetentionJob> logger)
{
    public const int BatchSize = 1000;
    public const int KeepPerProject = 20;

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(CancellationToken ct)
    {
        var deleted = await CleanAsync(ct);
        LogCleaned(logger, deleted);
    }

    /// <summary>Does the work; returns the number of runs removed.</summary>
    public async Task<int> CleanAsync(CancellationToken ct)
    {
        var cutoff = timeProvider.GetUtcNow() - TimeSpan.FromDays(Math.Max(0, options.Value.RunRetentionDays));
        var total = 0;

        while (true)
        {
            // "Recent" is by creation, whatever the status: a project that has only old failed runs still keeps its 20 newest.
            var deleted = await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM planner.sync_run
                WHERE id IN (
                    SELECT id FROM (
                        SELECT id, status, finished_at, started_at, created_at,
                               ROW_NUMBER() OVER (PARTITION BY project_id ORDER BY created_at DESC, id DESC) AS recency
                        FROM planner.sync_run) AS ranked
                    WHERE recency > {KeepPerProject}
                      AND status IN ('succeeded', 'failed', 'cancelled')
                      AND COALESCE(finished_at, started_at, created_at) < {cutoff}
                    ORDER BY created_at
                    LIMIT {BatchSize})
                """,
                ct);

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
