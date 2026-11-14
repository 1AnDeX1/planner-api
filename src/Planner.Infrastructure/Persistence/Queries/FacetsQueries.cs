using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Issues;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>One value of an eligible issue's snapshot and the number of such issues. The column names are the property names.</summary>
internal sealed class ValueCountRow
{
    public string Value { get; set; } = string.Empty;

    public int Count { get; set; }
}

/// <summary>
/// Types, components and labels of the eligible issues, from the snapshot (<c>issue_features</c>, not the current fields of the issue,
/// which are what the forecast must not look at). Arrays are unnested in SQL: a list mapped through a converter cannot be queried by EF.
/// </summary>
public sealed class FacetsQueries(AppDbContext db) : IFacetsQueries
{
    // The two array columns have a statement each: a column name can not be a parameter and is never spliced into the text.
    private const string ComponentsSql =
        """
        SELECT v AS "Value", count(*)::int AS "Count"
        FROM planner.issue i
        JOIN planner.issue_features f ON f.issue_id = i.id
        CROSS JOIN LATERAL unnest(f.components) AS v
        WHERE i.project_id = {0} AND i.is_eligible AND NOT i.deleted_in_tracker
        GROUP BY v
        ORDER BY count(*) DESC, v
        LIMIT {1}
        """;

    private const string LabelsSql =
        """
        SELECT v AS "Value", count(*)::int AS "Count"
        FROM planner.issue i
        JOIN planner.issue_features f ON f.issue_id = i.id
        CROSS JOIN LATERAL unnest(f.labels) AS v
        WHERE i.project_id = {0} AND i.is_eligible AND NOT i.deleted_in_tracker
        GROUP BY v
        ORDER BY count(*) DESC, v
        LIMIT {1}
        """;

    public async Task<FacetsDto> GetAsync(Guid projectId, int maxLabels, CancellationToken ct)
    {
        var types = await EligibleTypesAsync(db, projectId, ct);
        var components = await EligibleComponentsAsync(db, projectId, ct);
        var labels = await db.Database.SqlQueryRaw<ValueCountRow>(LabelsSql, projectId, maxLabels).ToListAsync(ct);

        return new FacetsDto(
            [.. types.Select(row => new FacetValueDto(row.Value, row.Count))],
            [.. components.Select(row => new FacetValueDto(row.Value, row.Count))],
            [.. labels.Select(row => new FacetValueDto(row.Value, row.Count))]);
    }

    internal static Task<List<ValueCountRow>> EligibleTypesAsync(AppDbContext db, Guid projectId, CancellationToken ct)
        => db.Database.SqlQuery<ValueCountRow>(
                $"""
                SELECT f.issue_type AS "Value", count(*)::int AS "Count"
                FROM planner.issue i
                JOIN planner.issue_features f ON f.issue_id = i.id
                WHERE i.project_id = {projectId} AND i.is_eligible AND NOT i.deleted_in_tracker
                GROUP BY f.issue_type
                ORDER BY count(*) DESC, f.issue_type
                """)
            .ToListAsync(ct);

    internal static Task<List<ValueCountRow>> EligibleComponentsAsync(AppDbContext db, Guid projectId, CancellationToken ct)
        => db.Database.SqlQueryRaw<ValueCountRow>(ComponentsSql, projectId, int.MaxValue).ToListAsync(ct);
}
