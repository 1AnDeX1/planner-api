using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;
using Planner.Infrastructure.Trackers.Jira.Http;
using Planner.Infrastructure.Trackers.Jira.Mapping;

namespace Planner.Infrastructure.Trackers.Jira;

/// <summary>
/// Reads the open issues of a project (plan 17) with <c>search/jql</c>. Jira pages by token and knows no offset, so the pages before the one
/// asked for are walked through. No field about people is asked for. A successful answer is kept for a minute (<see cref="JiraBacklogCache"/>).
/// </summary>
internal sealed class JiraBacklogReader
{
    private const string SearchPath = "/rest/api/3/search/jql";
    private const string SoftwareProject = "software";
    private const int PageSize = 100;

    // A paging that has not ended after this many pages is a loop of the server, not a long backlog.
    private const int MaxPages = 10_000;

    private static readonly string[] SystemFields =
        ["summary", "description", "issuetype", "components", "labels", "timeoriginalestimate", "status"];

    private readonly JiraHttpClient _http;
    private readonly JiraSiteCache _site;
    private readonly JiraBacklogCache _cache;

    public JiraBacklogReader(JiraHttpClient http, JiraSiteCache site, JiraBacklogCache cache)
    {
        _http = http;
        _site = site;
        _cache = cache;
    }

    public async Task<Result<TrackerBacklogPage>> SearchAsync(
        ConnectionInfo connection, string projectKey, BacklogQuery query, CancellationToken ct)
    {
        var key = JiraBacklogCache.KeyOf(connection, projectKey, query);
        if (_cache.TryGet(key, out var cached))
        {
            return cached;
        }

        var loaded = await LoadAsync(connection, projectKey, query, ct).ConfigureAwait(false);
        if (loaded.IsSuccess)
        {
            _cache.Set(key, loaded.Value);
        }

        return loaded;
    }

    private async Task<Result<TrackerBacklogPage>> LoadAsync(
        ConnectionInfo connection, string projectKey, BacklogQuery query, CancellationToken ct)
    {
        // The project comes first: a search of a project that does not exist is only a JQL error, and its type says whether it has sprints.
        var project = await _http
            .GetAsync<JiraProject>(connection, $"/rest/api/3/project/{Uri.EscapeDataString(projectKey)}", authenticated: true, ct)
            .ConfigureAwait(false);
        if (project.IsFailure)
        {
            return Result.Failure<TrackerBacklogPage>(project.Error!);
        }

        var agile = await AgileFieldsAsync(connection, ct).ConfigureAwait(false);
        if (agile.IsFailure)
        {
            return Result.Failure<TrackerBacklogPage>(agile.Error!);
        }

        var activeSprint = query.Scope == BacklogScope.ActiveSprint;

        // A company-managed Scrum project reports projectTypeKey "software" (live, 2026-11-29). TODO(verify): that only such projects have sprints.
        if (activeSprint
            && (agile.Value.SprintFieldId is null || !string.Equals(project.Value.ProjectTypeKey, SoftwareProject, StringComparison.OrdinalIgnoreCase)))
        {
            return TrackerErrors.SprintScopeUnsupported();
        }

        if (!string.IsNullOrWhiteSpace(query.Text) && JiraJql.SearchWords(query.Text).Length == 0)
        {
            return new TrackerBacklogPage([], HasMore: false);
        }

        var jql = JiraJql.OpenIssues(projectKey, activeSprint, query.Text, hasRank: agile.Value.RankFieldId is not null);
        string[] fields = agile.Value.SprintFieldId is { } sprint ? [.. SystemFields, sprint] : SystemFields;

        // One more than the page needs, to know whether there are further issues.
        var needed = query.Offset + query.Limit + 1;
        var found = new List<JiraIssue>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        string? token = null;

        for (var page = 0; page < MaxPages; page++)
        {
            var response = await _http.PostAsync<JiraIssueSearchResponse>(
                connection,
                SearchPath,
                new { jql, maxResults = PageSize, fields, nextPageToken = token },
                ct).ConfigureAwait(false);
            if (response.IsFailure)
            {
                return Result.Failure<TrackerBacklogPage>(response.Error!);
            }

            foreach (var issue in response.Value.Issues ?? [])
            {
                if (string.IsNullOrWhiteSpace(issue.Id))
                {
                    return TrackerErrors.BadResponse();
                }

                if (ids.Add(issue.Id))
                {
                    found.Add(issue);
                }
            }

            token = response.Value.IsLast == true || string.IsNullOrWhiteSpace(response.Value.NextPageToken) ? null : response.Value.NextPageToken;
            if (token is null || found.Count >= needed)
            {
                return Page(found, query, agile.Value.SprintFieldId);
            }

            if (!tokens.Add(token))
            {
                // The same token again would loop for ever.
                return TrackerErrors.BadResponse();
            }
        }

        return TrackerErrors.BadResponse();
    }

    private static Result<TrackerBacklogPage> Page(List<JiraIssue> found, BacklogQuery query, string? sprintFieldId)
    {
        var issues = new List<TrackerBacklogIssue>();
        foreach (var raw in found.Skip(query.Offset).Take(query.Limit))
        {
            if (JiraIssueMapper.MapOpen(raw, sprintFieldId, query.Offset + issues.Count + 1) is not { } issue)
            {
                return TrackerErrors.BadResponse();
            }

            issues.Add(issue);
        }

        return new TrackerBacklogPage(issues, HasMore: found.Count - query.Offset > query.Limit);
    }

    /// <summary>The Sprint and Rank fields of the site, told by their types (a custom field may have the same name); cached for six hours.</summary>
    private async Task<Result<AgileFields>> AgileFieldsAsync(ConnectionInfo connection, CancellationToken ct)
    {
        if (_site.TryGetAgileFields(connection, out var cached) && cached is not null)
        {
            return cached;
        }

        var fields = await _http
            .GetAsync<List<JiraFieldDefinition>>(connection, "/rest/api/3/field", authenticated: true, ct)
            .ConfigureAwait(false);
        if (fields.IsFailure)
        {
            return Result.Failure<AgileFields>(fields.Error!);
        }

        // Both types seen on a live site (2026-11-29, docs/jira-smoke.md).
        var agile = new AgileFields(
            IdOfType(fields.Value, "com.pyxis.greenhopper.jira:gh-sprint"),
            IdOfType(fields.Value, "com.pyxis.greenhopper.jira:gh-lexo-rank"));
        _site.SetAgileFields(connection, agile);
        return agile;
    }

    private static string? IdOfType(IEnumerable<JiraFieldDefinition> fields, string type)
        => fields.FirstOrDefault(field => string.Equals(field.Schema?.Custom, type, StringComparison.OrdinalIgnoreCase)
                                          && !string.IsNullOrWhiteSpace(field.Id))?.Id;
}
