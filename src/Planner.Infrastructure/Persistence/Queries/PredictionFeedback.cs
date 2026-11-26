using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>
/// The actual time of the forecasts follows the imported history (plan 10, 10.3; docs/DATABASE.md, section 6, query 7). Three statements in
/// the transaction of the sync run, each one touching only the forecasts of the project that are linked to an issue key. The rule "this
/// issue gives a fact" is: usable (eligible), not deleted in the tracker, completed, and its target time is the **logged time**: an
/// estimate is never a fact (plan 13, ADR 0014). A change of the stored value is written only when the value differs, so a run that
/// changed nothing changes no row.
/// </summary>
public sealed class PredictionFeedback : IPredictionFeedback
{
    private readonly AppDbContext _db;

    public PredictionFeedback(AppDbContext db)
    {
        _db = db;
    }

    public async Task<ActualsRefreshResult> RefreshActualsAsync(Guid projectId, DateTimeOffset now, CancellationToken ct)
    {
        DateTimeOffset? utc = now.ToUniversalTime();

        // 1. The issue behind the key has been imported.
        var linked = await _db.Predictions
            .Where(p => p.ProjectId == projectId
                        && p.LinkedExternalKey != null
                        && p.LinkedIssueId == null
                        && _db.Issues.Any(i => i.ProjectId == p.ProjectId && i.ExternalKey == p.LinkedExternalKey))
            .ExecuteUpdateAsync(
                set => set.SetProperty(
                    p => p.LinkedIssueId,
                    p => _db.Issues
                        .Where(i => i.ProjectId == p.ProjectId && i.ExternalKey == p.LinkedExternalKey)
                        .Select(i => (Guid?)i.Id)
                        .FirstOrDefault()),
                ct);

        // 2. The fact: the logged time of a completed, usable issue (written only when it differs from what is stored).
        var filled = await _db.Predictions
            .Where(p => p.ProjectId == projectId
                        && _db.Issues.Any(i => i.Id == p.LinkedIssueId
                                              && i.IsEligible && !i.DeletedInTracker && i.CompletedAt != null
                                              && i.TargetSource == TargetSource.Worklog
                                              && i.TargetMinutes != p.ActualEffortMinutes))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(
                        p => p.ActualEffortMinutes,
                        p => _db.Issues.Where(i => i.Id == p.LinkedIssueId).Select(i => i.TargetMinutes).FirstOrDefault())
                    .SetProperty(p => p.ActualFilledAt, utc),
                ct);

        // 3. A fact that stopped being true does not stay (the issue was reopened, became unusable, was deleted, or lost its worklog).
        var cleared = await _db.Predictions
            .Where(p => p.ProjectId == projectId
                        && p.ActualEffortMinutes != null
                        && !_db.Issues.Any(i => i.Id == p.LinkedIssueId
                                               && i.IsEligible && !i.DeletedInTracker && i.CompletedAt != null
                                               && i.TargetSource == TargetSource.Worklog))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(p => p.ActualEffortMinutes, (int?)null)
                    .SetProperty(p => p.ActualFilledAt, (DateTimeOffset?)null),
                ct);

        return new ActualsRefreshResult(linked, filled, cleared);
    }
}
