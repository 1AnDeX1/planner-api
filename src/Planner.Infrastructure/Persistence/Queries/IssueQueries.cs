using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Issues;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>One row of the search. The columns are named like the properties, in snake_case (the naming convention applies to queries too).</summary>
internal sealed class IssueSearchRow
{
    public Guid IssueId { get; set; }

    public string Key { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string IssueType { get; set; } = string.Empty;

    public DateTimeOffset CompletedAt { get; set; }

    public int ActiveMinutes { get; set; }

    public string Url { get; set; } = string.Empty;
}

/// <summary>
/// Read side of the issues for the forecast: how an issue is shown, the search "add an analog", the details. Everything is limited to the
/// project and, for search and details, to the usable (eligible, not deleted in the tracker) issues. No assignee or account is ever read.
/// </summary>
public sealed class IssueQueries(AppDbContext db) : IIssueQueries
{
    /// <summary>The longest description the details return, in characters.</summary>
    public const int MaxDescriptionLength = 4000;

    public Task<IssueLinkTarget?> FindByKeyAsync(Guid projectId, string issueKey, CancellationToken ct)
        => db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && issue.ExternalKey == issueKey)
            .Select(issue => new IssueLinkTarget(issue.Id, issue.IsEligible, issue.DeletedInTracker, issue.CompletedAt, issue.ActiveMinutes))
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, IssueDisplay>> GetDisplayAsync(Guid projectId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var wanted = ids.Distinct().ToArray();

        var rows = await db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && wanted.Contains(issue.Id))
            .Select(issue => new { issue.Id, issue.ExternalKey, issue.Summary, issue.Url, issue.IssueType })
            .ToListAsync(ct);

        return rows.ToDictionary(row => row.Id, row => new IssueDisplay(row.ExternalKey, row.Summary, row.Url, row.IssueType));
    }

    // The text is searched with ILIKE; %, _ and \ in what the user typed are escaped so that they mean themselves, not a pattern.
    // Order: the exact key, then keys that start with the text, then the more similar names (pg_trgm), then the newer issues.
    public async Task<IReadOnlyList<IssueSearchItemDto>> SearchEligibleAsync(Guid projectId, string q, int limit, CancellationToken ct)
    {
        var escaped = EscapeLikePattern(q);
        var prefix = escaped + "%";
        var contains = "%" + escaped + "%";

        var rows = await db.Database.SqlQuery<IssueSearchRow>(
                $"""
                SELECT i.id AS issue_id, i.external_key AS key, i.summary AS title, i.issue_type AS issue_type,
                       i.completed_at AS completed_at, i.active_minutes AS active_minutes, i.url AS url
                FROM planner.issue i
                WHERE i.project_id = {projectId} AND i.is_eligible AND NOT i.deleted_in_tracker
                  AND (i.external_key ILIKE {prefix} ESCAPE '\' OR i.summary ILIKE {contains} ESCAPE '\')
                ORDER BY (lower(i.external_key) = lower({q})) DESC,
                         (i.external_key ILIKE {prefix} ESCAPE '\') DESC,
                         similarity(i.summary, {q}) DESC,
                         i.completed_at DESC,
                         i.id
                LIMIT {limit}
                """)
            .ToListAsync(ct);

        return [.. rows.Select(row => new IssueSearchItemDto(row.IssueId, row.Key, row.Title, row.IssueType, row.CompletedAt, row.ActiveMinutes, row.Url))];
    }

    public async Task<IssueDetailsDto?> GetDetailsAsync(Guid projectId, Guid issueId, CancellationToken ct)
    {
        var issue = await db.Issues.AsNoTracking()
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
                i.ActiveMinutes,
                i.Episodes,
                i.Reopened,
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

        // The role is the one the status has now: the timeline is stored without it. No person appears here.
        var timeline = await (
                from interval in db.Set<StatusInterval>().AsNoTracking()
                join status in db.Set<ProjectStatus>().AsNoTracking() on interval.ProjectStatusId equals status.Id
                where interval.IssueId == issueId
                orderby interval.Seq
                select new IssueTimelineItemDto(status.Name, status.Role, interval.StartAt, interval.EndAt))
            .ToListAsync(ct);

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
            issue.ActiveMinutes ?? 0,
            issue.Episodes ?? 0,
            issue.Reopened,
            issue.CreatedAt,
            issue.CompletedAt!.Value,
            issue.Url,
            issue.Resolution,
            timeline);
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
