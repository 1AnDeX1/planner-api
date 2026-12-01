using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake;

/// <summary>The search of the open issues of a demo project (plan 17), answering as the port says a tracker does.</summary>
internal static class FakeBacklogSearch
{
    public static Result<TrackerBacklogPage> Run(FakeProjectData project, BacklogQuery query)
    {
        var backlog = project.Backlog;
        if (query.Scope == BacklogScope.ActiveSprint && backlog.SprintName is null)
        {
            return TrackerErrors.SprintScopeUnsupported();
        }

        var words = Words(query.Text);
        if (!string.IsNullOrWhiteSpace(query.Text) && words.Count == 0)
        {
            return new TrackerBacklogPage([], HasMore: false);
        }

        var rank = backlog.Ranking.Select((key, index) => (key, index)).ToDictionary(item => item.key, item => item.index, StringComparer.Ordinal);
        var found = project.AllIssues
            .Where(issue => !issue.IsDone)
            .Where(issue => query.Scope != BacklogScope.ActiveSprint || backlog.SprintKeys.Contains(issue.Key))
            .Where(issue => words.All(word => issue.Summary.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(issue => rank.GetValueOrDefault(issue.Key, int.MaxValue))
            .ThenBy(issue => BacklogGenerator.KeyNumber(issue.Key))
            .ThenBy(issue => issue.Key, StringComparer.Ordinal)
            .ToList();

        var page = found
            .Skip(query.Offset)
            .Take(query.Limit)
            .Select((issue, index) => new TrackerBacklogIssue(
                issue.Key,
                issue.Summary,
                issue.DescriptionPlain,
                issue.IssueType,
                issue.Components,
                issue.Labels,
                issue.OriginalEstimateMinutes,
                FakeBacklog.StatusOf(issue),
                backlog.SprintKeys.Contains(issue.Key) ? backlog.SprintName : null,
                query.Offset + index + 1))
            .ToList();

        return new TrackerBacklogPage(page, HasMore: found.Count - query.Offset > page.Count);
    }

    /// <summary>The words of a text: everything but letters, digits and apostrophes separates them.</summary>
    private static List<string> Words(string? text)
    {
        var cleaned = string.Concat((text ?? string.Empty).Select(c => char.IsLetterOrDigit(c) || c is '\'' or '’' or 'ʼ' ? c : ' '));
        return [.. cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word.Any(char.IsLetterOrDigit))];
    }
}
