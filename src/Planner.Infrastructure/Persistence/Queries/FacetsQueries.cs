using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Issues;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>One value of an eligible issue's snapshot and the number of such issues.</summary>
internal sealed class ValueCountRow
{
    public string Value { get; set; } = string.Empty;

    public int Count { get; set; }
}

/// <summary>
/// Types, components and labels of the eligible issues, from the snapshot (<c>issue_features</c>, not the current fields of the issue,
/// which are what the forecast must not look at). Types are grouped by the database. Components and labels are lists mapped through a
/// converter, which EF cannot unnest, so the lists of the eligible issues are read and counted here. Values with the same count are ordered
/// by the value, ordinally.
/// </summary>
public sealed class FacetsQueries : IFacetsQueries
{
    private readonly AppDbContext _db;

    public FacetsQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<FacetsDto> GetAsync(Guid projectId, int maxLabels, CancellationToken ct)
    {
        var types = await EligibleTypesAsync(_db, projectId, ct);
        var components = await EligibleComponentsAsync(_db, projectId, ct);
        var labels = await EligibleLabelsAsync(_db, projectId, maxLabels, ct);

        return new FacetsDto(
            [.. types.Select(row => new FacetValueDto(row.Value, row.Count))],
            [.. components.Select(row => new FacetValueDto(row.Value, row.Count))],
            [.. labels.Select(row => new FacetValueDto(row.Value, row.Count))]);
    }

    public async Task<IReadOnlyList<FacetValueDto>> GetTypesAsync(Guid projectId, CancellationToken ct)
        => [.. (await EligibleTypesAsync(_db, projectId, ct)).Select(row => new FacetValueDto(row.Value, row.Count))];

    internal static async Task<List<ValueCountRow>> EligibleTypesAsync(AppDbContext db, Guid projectId, CancellationToken ct)
    {
        var groups = await EligibleFeatures(db, projectId)
            .GroupBy(i => i.Features!.IssueType)
            .Select(group => new { Value = group.Key, Count = group.Count() })
            .ToListAsync(ct);

        return Ranked(groups.Select(group => new ValueCountRow { Value = group.Value, Count = group.Count }), int.MaxValue);
    }

    internal static async Task<List<ValueCountRow>> EligibleComponentsAsync(AppDbContext db, Guid projectId, CancellationToken ct)
    {
        var lists = await EligibleFeatures(db, projectId).Select(i => i.Features!.Components).ToListAsync(ct);
        return Ranked(Count(lists), int.MaxValue);
    }

    private static async Task<List<ValueCountRow>> EligibleLabelsAsync(AppDbContext db, Guid projectId, int limit, CancellationToken ct)
    {
        var lists = await EligibleFeatures(db, projectId).Select(i => i.Features!.Labels).ToListAsync(ct);
        return Ranked(Count(lists), limit);
    }

    // The issues that are usable and have a snapshot.
    private static IQueryable<Issue> EligibleFeatures(AppDbContext db, Guid projectId)
        => db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker && i.Features != null);

    // A value counts once for every time it appears in a list, as the rows of an unnested array would.
    private static IEnumerable<ValueCountRow> Count(IEnumerable<IReadOnlyList<string>> lists)
        => lists
            .SelectMany(list => list)
            .GroupBy(value => value, StringComparer.Ordinal)
            .Select(group => new ValueCountRow { Value = group.Key, Count = group.Count() });

    // Most frequent first, then by the value.
    private static List<ValueCountRow> Ranked(IEnumerable<ValueCountRow> rows, int limit)
        => [.. rows.OrderByDescending(row => row.Count).ThenBy(row => row.Value, StringComparer.Ordinal).Take(limit)];
}
