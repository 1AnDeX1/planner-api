using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;

namespace Planner.Infrastructure.Persistence.Queries;

internal sealed class EstimateSampleRow
{
    public int IssueCount { get; set; }

    public double? MedianRatio { get; set; }

    public int WithinCount { get; set; }
}

internal sealed class ForecastSampleRow
{
    public int ForecastCount { get; set; }

    public int WithinCount { get; set; }

    public double? MedianRatio { get; set; }
}

internal sealed class TrustRow
{
    public string? CreatedMonth { get; set; }

    public int ForecastCount { get; set; }

    public int AuthorCount { get; set; }

    public int WithinCount { get; set; }

    public double? MedianRatio { get; set; }
}

internal sealed class EstimationRow
{
    public string GroupValue { get; set; } = string.Empty;

    public int IssueCount { get; set; }

    public int PersonCount { get; set; }

    public double? MedianRatio { get; set; }

    public int WithinCount { get; set; }
}

/// <summary>
/// The SQL behind the profile of accuracy, "can I trust it" and the team analytics (docs/DATABASE.md, section 6, queries 5, 6, 8). Percentiles are
/// <c>percentile_cont(0.5)</c>. "Within the factor" is exact arithmetic on <c>numeric</c>: <c>estimate / f ≤ actual ≤ estimate × f</c> written as
/// <c>actual × f ≥ estimate</c> and <c>actual ≤ estimate × f</c>, so that a ratio of exactly 1.5 or 1/1.5 counts as inside, with no rounding in the way.
/// The profile queries have the user as a predicate (<c>linked_user_id</c> / <c>created_by_user_id</c>), with nothing to leave it out.
/// </summary>
public sealed class AccuracyQueries(AppDbContext db) : IAccuracyQueries
{
    public Task<bool> HasTrackerLinkAsync(Guid projectId, Guid currentUserId, CancellationToken ct)
        => db.TrackerPeople.AsNoTracking().AnyAsync(
            person => person.LinkedUserId == currentUserId
                      && db.Projects.Any(project => project.Id == projectId && project.ConnectionId == person.ConnectionId),
            ct);

    public async Task<EstimateSample> GetOwnEstimatesAsync(Guid projectId, Guid currentUserId, decimal factor, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<EstimateSampleRow>(
                $"""
                SELECT count(*)::int AS issue_count,
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY i.active_minutes::double precision / i.original_estimate_minutes) AS median_ratio,
                       (count(*) FILTER (WHERE i.active_minutes::numeric * {factor} >= i.original_estimate_minutes
                                           AND i.active_minutes <= i.original_estimate_minutes::numeric * {factor}))::int AS within_count
                FROM planner.issue i
                JOIN planner.tracker_person p ON p.id = i.primary_person_id
                WHERE i.project_id = {projectId}
                  AND p.linked_user_id = {currentUserId}
                  AND i.is_eligible AND NOT i.deleted_in_tracker
                  AND i.original_estimate_minutes > 0
                """)
            .SingleAsync(ct);

        return new EstimateSample(row.IssueCount, row.MedianRatio, row.WithinCount);
    }

    public async Task<ForecastSample> GetOwnForecastsAsync(Guid projectId, Guid currentUserId, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<ForecastSampleRow>(
                $"""
                SELECT count(*)::int AS forecast_count,
                       (count(*) FILTER (WHERE actual_active_minutes >= p15_minutes AND actual_active_minutes <= p85_minutes))::int AS within_count,
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY actual_active_minutes::double precision / NULLIF(p50_minutes, 0)) AS median_ratio
                FROM planner.prediction
                WHERE project_id = {projectId}
                  AND created_by_user_id = {currentUserId}
                  AND status = 'ok'
                  AND actual_active_minutes IS NOT NULL
                """)
            .SingleAsync(ct);

        return new ForecastSample(row.ForecastCount, row.WithinCount, row.MedianRatio);
    }

    public async Task<IReadOnlyList<TrustGroupRow>> GetTrustGroupsAsync(
        Guid projectId, DateTimeOffset from, DateTimeOffset to, int minAuthors, CancellationToken ct)
    {
        var start = from.ToUniversalTime();
        var end = to.ToUniversalTime();

        // One row per calendar month in UTC (all of them: the use case hides the small ones), and one row, with a null month, for the
        // whole window computed over the forecasts of the months that have enough authors only (a month that will be hidden is not in it).
        var rows = await db.Database.SqlQuery<TrustRow>(
                $"""
                WITH f AS (
                    SELECT to_char(created_at AT TIME ZONE 'UTC', 'YYYY-MM') AS created_month,
                           created_by_user_id, actual_active_minutes, p15_minutes, p50_minutes, p85_minutes
                    FROM planner.prediction
                    WHERE project_id = {projectId}
                      AND status = 'ok'
                      AND actual_active_minutes IS NOT NULL
                      AND created_at >= {start} AND created_at <= {end}),
                shown AS (
                    SELECT created_month FROM f GROUP BY created_month HAVING count(DISTINCT created_by_user_id) >= {minAuthors})
                SELECT created_month,
                       count(*)::int AS forecast_count,
                       count(DISTINCT created_by_user_id)::int AS author_count,
                       (count(*) FILTER (WHERE actual_active_minutes >= p15_minutes AND actual_active_minutes <= p85_minutes))::int AS within_count,
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY actual_active_minutes::double precision / NULLIF(p50_minutes, 0)) AS median_ratio
                FROM f
                GROUP BY created_month
                UNION ALL
                SELECT NULL::text,
                       count(*)::int,
                       count(DISTINCT created_by_user_id)::int,
                       (count(*) FILTER (WHERE actual_active_minutes >= p15_minutes AND actual_active_minutes <= p85_minutes))::int,
                       percentile_cont(0.5) WITHIN GROUP (ORDER BY actual_active_minutes::double precision / NULLIF(p50_minutes, 0))
                FROM f
                WHERE created_month IN (SELECT created_month FROM shown)
                """)
            .ToListAsync(ct);

        return [.. rows.Select(row => new TrustGroupRow(row.CreatedMonth, row.ForecastCount, row.AuthorCount, row.WithinCount, row.MedianRatio))];
    }

    public async Task<IReadOnlyList<EstimationGroupRow>> GetEstimationGroupsAsync(
        Guid projectId, EstimationGrouping grouping, decimal factor, CancellationToken ct)
    {
        var rows = grouping == EstimationGrouping.Type
            ? await db.Database.SqlQuery<EstimationRow>(
                    $"""
                    SELECT f.issue_type AS group_value,
                           count(*)::int AS issue_count,
                           count(DISTINCT i.primary_person_id)::int AS person_count,
                           percentile_cont(0.5) WITHIN GROUP (ORDER BY i.active_minutes::double precision / i.original_estimate_minutes) AS median_ratio,
                           (count(*) FILTER (WHERE i.active_minutes::numeric * {factor} >= i.original_estimate_minutes
                                               AND i.active_minutes <= i.original_estimate_minutes::numeric * {factor}))::int AS within_count
                    FROM planner.issue i
                    JOIN planner.issue_features f ON f.issue_id = i.id
                    WHERE i.project_id = {projectId}
                      AND i.is_eligible AND NOT i.deleted_in_tracker
                      AND i.original_estimate_minutes > 0
                      AND f.issue_type IS NOT NULL
                    GROUP BY f.issue_type
                    """)
                .ToListAsync(ct)
            : await db.Database.SqlQuery<EstimationRow>(
                    $"""
                    SELECT c.group_value AS group_value,
                           count(*)::int AS issue_count,
                           count(DISTINCT i.primary_person_id)::int AS person_count,
                           percentile_cont(0.5) WITHIN GROUP (ORDER BY i.active_minutes::double precision / i.original_estimate_minutes) AS median_ratio,
                           (count(*) FILTER (WHERE i.active_minutes::numeric * {factor} >= i.original_estimate_minutes
                                               AND i.active_minutes <= i.original_estimate_minutes::numeric * {factor}))::int AS within_count
                    FROM planner.issue i
                    JOIN planner.issue_features f ON f.issue_id = i.id
                    CROSS JOIN LATERAL unnest(f.components) AS c(group_value)
                    WHERE i.project_id = {projectId}
                      AND i.is_eligible AND NOT i.deleted_in_tracker
                      AND i.original_estimate_minutes > 0
                    GROUP BY c.group_value
                    """)
                .ToListAsync(ct);

        return [.. rows.Select(row => new EstimationGroupRow(row.GroupValue, row.IssueCount, row.PersonCount, row.MedianRatio, row.WithinCount))];
    }
}
