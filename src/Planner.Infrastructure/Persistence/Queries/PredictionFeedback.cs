using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>
/// The actual time of the forecasts follows the imported history (plan 10, 10.3; docs/DATABASE.md, section 6, query 7). Three statements in
/// the transaction of the sync run, each one touching only the forecasts of the project that are linked to an issue key. The rule "this
/// issue gives a fact" is: usable (eligible), not deleted in the tracker, completed. A change of the stored value is written only when the value
/// differs, so a run that changed nothing changes no row.
/// </summary>
public sealed class PredictionFeedback(AppDbContext db) : IPredictionFeedback
{
    public async Task<ActualsRefreshResult> RefreshActualsAsync(Guid projectId, DateTimeOffset now, CancellationToken ct)
    {
        var utc = now.ToUniversalTime();

        // 1. The issue behind the key has been imported.
        var linked = await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE planner.prediction p
            SET linked_issue_id = i.id
            FROM planner.issue i
            WHERE p.project_id = {projectId}
              AND p.linked_external_key IS NOT NULL
              AND p.linked_issue_id IS NULL
              AND i.project_id = p.project_id
              AND i.external_key = p.linked_external_key
            """,
            ct);

        // 2. The fact: the active time of a completed, usable issue.
        var filled = await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE planner.prediction p
            SET actual_active_minutes = i.active_minutes, actual_filled_at = {utc}
            FROM planner.issue i
            WHERE p.project_id = {projectId}
              AND p.linked_issue_id = i.id
              AND i.is_eligible AND NOT i.deleted_in_tracker AND i.completed_at IS NOT NULL
              AND p.actual_active_minutes IS DISTINCT FROM i.active_minutes
            """,
            ct);

        // 3. A fact that stopped being true does not stay (the issue was reopened, became unusable, was deleted).
        var cleared = await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE planner.prediction p
            SET actual_active_minutes = NULL, actual_filled_at = NULL
            WHERE p.project_id = {projectId}
              AND p.actual_active_minutes IS NOT NULL
              AND NOT EXISTS (
                  SELECT 1 FROM planner.issue i
                  WHERE i.id = p.linked_issue_id
                    AND i.is_eligible AND NOT i.deleted_in_tracker AND i.completed_at IS NOT NULL)
            """,
            ct);

        return new ActualsRefreshResult(linked, filled, cleared);
    }
}
