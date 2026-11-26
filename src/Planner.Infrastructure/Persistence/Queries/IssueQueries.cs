using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Issues;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>
/// Read side of the issues for the forecast: how an issue is shown, the search "add an analog", the details. Everything is limited to the
/// project and, for search and details, to the usable (eligible, not deleted in the tracker) issues. No assignee or account is ever read.
/// </summary>
public sealed class IssueQueries : IIssueQueries
{
    /// <summary>The longest description the details return, in characters.</summary>
    public const int MaxDescriptionLength = 4000;

    private readonly AppDbContext _db;

    public IssueQueries(AppDbContext db)
    {
        _db = db;
    }

    public Task<IssueLinkTarget?> FindByKeyAsync(Guid projectId, string issueKey, CancellationToken ct)
        => _db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && issue.ExternalKey == issueKey)
            .Select(issue => new IssueLinkTarget(issue.Id, issue.IsEligible, issue.DeletedInTracker, issue.CompletedAt, issue.TargetSource, issue.TargetMinutes))
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, IssueDisplay>> GetDisplayAsync(Guid projectId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToArray();

        var rows = await _db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && wanted.Contains(issue.Id))
            .Select(issue => new { issue.Id, issue.ExternalKey, issue.Summary, issue.Url, issue.IssueType, issue.IsDone, issue.IsEligible, issue.DeletedInTracker, issue.TimeSpentMinutes })
            .ToListAsync(ct);

        return rows.ToDictionary(row => row.Id, row => new IssueDisplay(
            row.ExternalKey,
            row.Summary,
            row.Url,
            row.IssueType,
            new IssueActualState(row.IsDone, row.IsEligible, row.DeletedInTracker, row.TimeSpentMinutes)));
    }

    // The text is searched with ILIKE; %, _ and \ in what the user typed are escaped so that they mean themselves, not a pattern.
    // Order: the exact key, then keys that start with the text, then the more similar names (pg_trgm), then the newer issues.
    public async Task<IReadOnlyList<IssueSearchItemDto>> SearchEligibleAsync(Guid projectId, string q, int limit, CancellationToken ct)
    {
        var escaped = EscapeLikePattern(q);
        var prefix = escaped + "%";
        var contains = "%" + escaped + "%";

        return await _db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker
                        && (EF.Functions.ILike(i.ExternalKey, prefix, "\\") || EF.Functions.ILike(i.Summary, contains, "\\")))
            .OrderByDescending(i => EF.Functions.ILike(i.ExternalKey, escaped, "\\"))
            .ThenByDescending(i => EF.Functions.ILike(i.ExternalKey, prefix, "\\"))
            .ThenByDescending(i => EF.Functions.TrigramsSimilarity(i.Summary, q))
            .ThenByDescending(i => i.CompletedAt)
            .ThenBy(i => i.Id)
            .Take(limit)
            .Select(i => new IssueSearchItemDto(i.Id, i.ExternalKey, i.Summary, i.IssueType, i.CompletedAt!.Value, i.TargetMinutes!.Value, i.TargetSource!.Value, i.Url))
            .ToListAsync(ct);
    }

    public async Task<IssueDetailsDto?> GetDetailsAsync(Guid projectId, Guid issueId, CancellationToken ct)
    {
        var issue = await _db.Issues.AsNoTracking()
            .Where(i => i.Id == issueId && i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker)
            .Select(i => new
            {
                i.Id,
                i.ExternalKey,
                i.Summary,
                i.Description,
                i.IssueType,
                i.Priority,
                i.Components,
                i.Labels,
                i.Features!.Complexity,
                i.StoryPoints,
                i.OriginalEstimateMinutes,
                i.TimeSpentMinutes,
                i.TargetMinutes,
                i.TargetSource,
                i.CreatedAt,
                i.CompletedAt,
                i.Url,
                i.Resolution,
            })
            .SingleOrDefaultAsync(ct);

        if (issue is null)
        {
            return null;
        }


        var (description, truncated) = Truncate(issue.Description);
        return new IssueDetailsDto(
            issue.Id,
            issue.ExternalKey,
            issue.Summary,
            description,
            truncated,
            issue.IssueType,
            issue.Priority,
            issue.Components,
            issue.Labels,
            issue.Complexity,
            issue.StoryPoints,
            issue.OriginalEstimateMinutes,
            issue.TimeSpentMinutes,
            issue.TargetMinutes!.Value,
            issue.TargetSource!.Value,
            issue.CreatedAt,
            issue.CompletedAt!.Value,
            issue.Url,
            issue.Resolution);
    }

    /// <summary>Escapes <c>\</c>, <c>%</c> and <c>_</c> for a LIKE pattern whose escape character is the backslash.</summary>
    public static string EscapeLikePattern(string text)
        => text.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static (string Text, bool Truncated) Truncate(string description)
    {
        if (description.Length <= MaxDescriptionLength)
        {
            return (description, false);
        }

        // Do not cut a character in two (a surrogate pair is one character).
        var length = char.IsHighSurrogate(description[MaxDescriptionLength - 1]) ? MaxDescriptionLength - 1 : MaxDescriptionLength;
        return (description[..length], true);
    }
}
