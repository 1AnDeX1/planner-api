using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// Removes refresh tokens that expired, or were revoked, more than <c>Cleanup:RefreshTokenRetentionDays</c> ago (daily, 03:30 UTC).
/// Younger tokens stay, so the chains that the reuse detection needs (it looks back seconds, not days) are never touched. Idempotent,
/// works in batches of 1000, and logs only counts.
/// </summary>
public sealed partial class RefreshTokenCleanupJob
{
    public const int BatchSize = 1000;

    private readonly AppDbContext _db;
    private readonly IOptions<CleanupOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RefreshTokenCleanupJob> _logger;

    public RefreshTokenCleanupJob(
        AppDbContext db,
        IOptions<CleanupOptions> options,
        TimeProvider timeProvider,
        ILogger<RefreshTokenCleanupJob> logger)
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

    /// <summary>Does the work; returns the number of tokens removed.</summary>
    public async Task<int> CleanAsync(CancellationToken ct)
    {
        var cutoff = _timeProvider.GetUtcNow() - TimeSpan.FromDays(Math.Max(0, _options.Value.RefreshTokenRetentionDays));
        var total = 0;

        // A token that a younger one still points to (replaced_by_id, NO ACTION) is skipped in this round: the chain is removed from its oldest
        // end, one round per link, until nothing is left to remove. Such a pointer never outlives the token it points from, because a token is
        // revoked when it is replaced, long before the replacement expires.
        while (true)
        {
            var deleted = await _db.RefreshTokens
                .Where(token => (token.ExpiresAt < cutoff || token.RevokedAt < cutoff)
                                && !_db.RefreshTokens.Any(next => next.ReplacedById == token.Id))
                .OrderBy(token => token.Id)
                .Take(BatchSize)
                .ExecuteDeleteAsync(ct);

            if (deleted == 0)
            {
                return total;
            }

            total += deleted;
        }
    }

    [LoggerMessage(EventId = 400, Level = LogLevel.Information, Message = "Refresh token cleanup removed {Deleted} token(s)")]
    private static partial void LogCleaned(ILogger logger, int deleted);
}
