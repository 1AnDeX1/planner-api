using Microsoft.EntityFrameworkCore;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// Replacing the timeline of an issue deletes its old intervals and inserts new ones with the same sequence numbers, and EF does not
/// promise the order of the commands for <c>UNIQUE (issue_id, seq)</c>. So the old rows are deleted first by their issue
/// (<c>ExecuteDelete</c>), and only then does EF insert the new ones. Both steps run in one transaction.
/// </summary>
internal static class TimelineReplacement
{
    /// <summary>The issues whose intervals are being deleted and inserted by the same save.</summary>
    public static Guid[] Pending(AppDbContext db)
    {
        db.ChangeTracker.DetectChanges();

        var intervals = db.ChangeTracker.Entries<StatusInterval>().ToList();
        var deleted = intervals.Where(entry => entry.State == EntityState.Deleted).Select(entry => entry.Entity.IssueId);
        var added = intervals.Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity.IssueId);

        return deleted.Intersect(added).ToArray();
    }

    public static async Task DeleteOldIntervalsAsync(AppDbContext db, Guid[] issueIds, CancellationToken ct)
    {
        foreach (var issueId in issueIds)
        {
            await db.Set<StatusInterval>().Where(interval => interval.IssueId == issueId).ExecuteDeleteAsync(ct);

            // The rows are gone: EF must not try to delete them again (that would find no row and fail).
            foreach (var entry in db.ChangeTracker.Entries<StatusInterval>().Where(entry => entry.State == EntityState.Deleted && entry.Entity.IssueId == issueId).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }
}
