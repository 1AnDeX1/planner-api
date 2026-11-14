using System.Globalization;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Http;
using Planner.Infrastructure.Trackers.Jira.Mapping;

namespace Planner.Infrastructure.Trackers.Jira;

/// <summary>
/// Jira Cloud as a tracker (plan 08). Orchestration and the mapping of errors only: the HTTP is in <see cref="JiraHttpClient"/>, the reading
/// of issues in <see cref="JiraIssueReader"/>, the translation in <c>Mapping/</c>. <b>Read only</b>: the only POST requests are searches
/// and bulk reads. Nothing about people is kept: no names, no e-mail addresses, only account ids.
/// </summary>
internal sealed class JiraTrackerAdapter(
    JiraHttpClient http,
    JiraIssueReader issues,
    JiraSiteCache cache) : ITrackerAdapter
{
    private const int PageSizeOfProjects = 50;
    private const int MaxPages = 10_000;
    private const string SearchPath = "/rest/api/3/search/jql";

    private static readonly string[] SearchFields = ["updated"];

    public TrackerType Type => TrackerType.Jira;

    public TrackerCapabilities Capabilities { get; } = new(
        CreationSnapshotNative: false,
        HasBulkHistory: true,
        SupportsSprints: false,
        SupportsLinks: false,
        MaxPageSize: 100);

    public async Task<Result<ConnectionCheck>> TestConnectionAsync(ConnectionInfo connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // Authentication first. Of the answer only the time zone is kept (in memory, for the dates of a JQL query): who the user is stays unread.
        var myself = await http.GetAsync<JiraMyself>(connection, "/rest/api/3/myself", authenticated: true, ct).ConfigureAwait(false);
        if (myself.IsFailure)
        {
            return Result.Failure<ConnectionCheck>(myself.Error!);
        }

        cache.SetTimeZone(connection, Blank(myself.Value.TimeZone));

        var server = await http.GetAsync<JiraServerInfo>(connection, "/rest/api/3/serverInfo", authenticated: true, ct).ConfigureAwait(false);
        if (server.IsFailure)
        {
            return Result.Failure<ConnectionCheck>(server.Error!);
        }

        // TODO(verify): GET {BaseUrl}/_edge/tenant_info is not in the public API reference; without a cloud id the connection simply has none.
        var tenant = await http.GetAsync<JiraTenantInfo>(connection, "/_edge/tenant_info", authenticated: false, ct).ConfigureAwait(false);
        var cloudId = tenant.IsSuccess ? Blank(tenant.Value.CloudId) : null;

        return new ConnectionCheck(cloudId, Blank(server.Value.ServerTitle));
    }

    public async Task<Result<IReadOnlyList<TrackerProject>>> ListProjectsAsync(ConnectionInfo connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var projects = new List<TrackerProject>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        var startAt = 0;

        for (var page = 0; page < MaxPages; page++)
        {
            var path = $"/rest/api/3/project/search?startAt={startAt.ToString(CultureInfo.InvariantCulture)}&maxResults={PageSizeOfProjects.ToString(CultureInfo.InvariantCulture)}";
            var response = await http.GetAsync<JiraProjectPage>(connection, path, authenticated: true, ct).ConfigureAwait(false);
            if (response.IsFailure)
            {
                return Result.Failure<IReadOnlyList<TrackerProject>>(response.Error!);
            }

            var values = response.Value.Values ?? [];
            foreach (var project in values)
            {
                if (Blank(project.Id) is not { } id || Blank(project.Key) is not { } key)
                {
                    return TrackerErrors.BadResponse();
                }

                if (known.Add(id))
                {
                    projects.Add(new TrackerProject(id, key, Blank(project.Name) ?? key));
                }
            }

            var last = response.Value.IsLast ?? values.Count < (response.Value.MaxResults ?? PageSizeOfProjects);
            if (last || values.Count == 0)
            {
                return projects;
            }

            startAt += values.Count;
        }

        return TrackerErrors.BadResponse();
    }

    public async Task<Result<IReadOnlyList<TrackerStatus>>> ListStatusesAsync(ConnectionInfo connection, string projectKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projectKey);
        ct.ThrowIfCancellationRequested();

        // TODO(verify): the answer is an array with one entry per issue type, each with its own statuses[].
        var response = await http.GetAsync<List<JiraIssueTypeStatuses>>(
            connection, $"/rest/api/3/project/{Uri.EscapeDataString(projectKey)}/statuses", authenticated: true, ct).ConfigureAwait(false);
        if (response.IsFailure)
        {
            return Result.Failure<IReadOnlyList<TrackerStatus>>(response.Error!);
        }

        // The statuses of all issue types united by id; the position is the order of first appearance.
        var statuses = new List<TrackerStatus>();
        var known = new HashSet<string>(StringComparer.Ordinal);

        foreach (var status in response.Value.SelectMany(type => type.Statuses ?? []))
        {
            if (Blank(status.Id) is not { } id)
            {
                return TrackerErrors.BadResponse();
            }

            if (known.Add(id))
            {
                statuses.Add(new TrackerStatus(
                    id,
                    Blank(status.Name) ?? id,
                    JiraIssueMapper.CategoryOf(status.StatusCategory?.Key),
                    Position: statuses.Count + 1,
                    InWorkflow: true));
            }
        }

        return statuses;
    }

    public async Task<Result<TrackerIdPage>> ListCompletedIssueIdsAsync(
        ConnectionInfo connection, string projectKey, DateTimeOffset? updatedSince, string? pageToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projectKey);
        ct.ThrowIfCancellationRequested();

        // A search of a project that does not exist is a 400 of JQL, which cannot be told from a mistake of the adapter: the project is asked for first
        // (once per listing; later pages have a token, which Jira issued for this very project).
        if (pageToken is null)
        {
            var project = await EnsureProjectAsync(connection, projectKey, ct).ConfigureAwait(false);
            if (project.IsFailure)
            {
                return Result.Failure<TrackerIdPage>(project.Error!);
            }
        }

        string? timeZone = null;
        if (updatedSince is not null)
        {
            var zone = await UserTimeZoneAsync(connection, ct).ConfigureAwait(false);
            if (zone.IsFailure)
            {
                return Result.Failure<TrackerIdPage>(zone.Error!);
            }

            timeZone = zone.Value;
        }

        var response = await http.PostAsync<JiraSearchResponse>(
            connection,
            SearchPath,
            new
            {
                jql = JiraJql.CompletedIssues(projectKey, updatedSince, timeZone),
                maxResults = Capabilities.MaxPageSize,
                fields = SearchFields,
                nextPageToken = pageToken,
            },
            ct).ConfigureAwait(false);
        if (response.IsFailure)
        {
            return Result.Failure<TrackerIdPage>(response.Error!);
        }

        var next = response.Value.IsLast == true ? null : Blank(response.Value.NextPageToken);
        if (next is not null && string.Equals(next, pageToken, StringComparison.Ordinal))
        {
            // The same token again: the listing would never end.
            return TrackerErrors.BadResponse();
        }

        var found = new List<(string Id, DateTimeOffset? Updated)>();
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var issue in response.Value.Issues ?? [])
        {
            if (Blank(issue.Id) is not { } id)
            {
                return TrackerErrors.BadResponse();
            }

            var updated = issue.Fields is { } fields ? JiraTime.Parse(fields.Updated) : null;

            // The query starts a minute early on purpose; what the port promises is "not before updatedSince".
            if (updatedSince is { } since && updated is { } value && value < since)
            {
                continue;
            }

            if (ids.Add(id))
            {
                found.Add((id, updated));
            }
        }

        // The port orders by (UpdatedAt, ExternalId) with the ids as text. Jira orders ties by issue key, which differs only for equal moments;
        // within one page the order is made exact (across a page boundary Jira's order stays).
        var ordered = found
            .OrderBy(item => item.Updated ?? DateTimeOffset.MaxValue)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .Select(item => item.Id)
            .ToList();

        return new TrackerIdPage(ordered, next);
    }

    public async Task<Result<IReadOnlyList<TrackerIssue>>> GetIssuesWithHistoryAsync(
        ConnectionInfo connection, string projectKey, IReadOnlyList<string> externalIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projectKey);
        ArgumentNullException.ThrowIfNull(externalIds);
        ct.ThrowIfCancellationRequested();

        var project = await EnsureProjectAsync(connection, projectKey, ct).ConfigureAwait(false);
        if (project.IsFailure)
        {
            return Result.Failure<IReadOnlyList<TrackerIssue>>(project.Error!);
        }

        // Ids of other projects are not filtered out: an issue that was moved keeps its id and gets the key of its new project.
        return await issues.LoadAsync(connection, externalIds, ct).ConfigureAwait(false);
    }

    public async Task<Result<TrackerIssue?>> GetIssueByKeyAsync(ConnectionInfo connection, string projectKey, string issueKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projectKey);
        ArgumentNullException.ThrowIfNull(issueKey);
        ct.ThrowIfCancellationRequested();

        var project = await EnsureProjectAsync(connection, projectKey, ct).ConfigureAwait(false);
        if (project.IsFailure)
        {
            return Result.Failure<TrackerIssue?>(project.Error!);
        }

        var key = issueKey.Trim();
        if (key.Length == 0)
        {
            return Result.Success<TrackerIssue?>(null);
        }

        // bulkfetch finds a key without regard to its case and follows a key that was changed by a move.
        var loaded = await issues.LoadAsync(connection, [key], ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return Result.Failure<TrackerIssue?>(loaded.Error!);
        }

        // An issue that now belongs to another project is not an issue of this one.
        var issue = loaded.Value.FirstOrDefault(item => item.Key.StartsWith(projectKey + "-", StringComparison.OrdinalIgnoreCase));
        return Result.Success<TrackerIssue?>(issue);
    }

    public async Task<Result<IReadOnlyList<TrackerPersonHit>>> FindPersonsAsync(ConnectionInfo connection, string query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();

        var text = query.Trim();
        if (text.Length < 2)
        {
            return Result.Success<IReadOnlyList<TrackerPersonHit>>([]);
        }

        // TODO(verify): needs the permission "Browse users and groups"; Jira matches the start of the name or e-mail address (the e-mail address is
        // never read). Neither the query nor the answer is logged (the HTTP client logs the path without its query).
        var response = await http.GetAsync<List<JiraUser>>(
            connection, $"/rest/api/3/user/search?query={Uri.EscapeDataString(text)}&maxResults=50", authenticated: true, ct).ConfigureAwait(false);
        if (response.IsFailure)
        {
            return Result.Failure<IReadOnlyList<TrackerPersonHit>>(response.Error!);
        }

        var hits = response.Value
            .Where(user => user.Active != false && Blank(user.AccountId) is not null)
            .Select(user => new TrackerPersonHit(
                user.AccountId!.Trim(),
                Blank(user.DisplayName) ?? user.AccountId.Trim(),
                string.Equals(user.AccountType, "app", StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(hit => hit.ExternalAccountId, StringComparer.Ordinal)
            .OrderBy(hit => hit.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(hit => hit.ExternalAccountId, StringComparer.Ordinal)
            .Take(20)
            .ToList();

        return hits;
    }

    public Uri BuildIssueUrl(ConnectionInfo connection, string projectKey, string issueKey)
        => new($"{connection.BaseUrl.TrimEnd('/')}/browse/{Uri.EscapeDataString(issueKey)}", UriKind.Absolute);

    private async Task<Result> EnsureProjectAsync(ConnectionInfo connection, string projectKey, CancellationToken ct)
    {
        // TODO(verify): 404 means "no such project or no permission to see it".
        var project = await http.GetAsync<JiraProject>(connection, $"/rest/api/3/project/{Uri.EscapeDataString(projectKey)}", authenticated: true, ct).ConfigureAwait(false);
        return project.IsFailure ? Result.Failure(project.Error!) : Result.Success();
    }

    private async Task<Result<string?>> UserTimeZoneAsync(ConnectionInfo connection, CancellationToken ct)
    {
        if (cache.TryGetTimeZone(connection, out var cached))
        {
            return cached;
        }

        var myself = await http.GetAsync<JiraMyself>(connection, "/rest/api/3/myself", authenticated: true, ct).ConfigureAwait(false);
        if (myself.IsFailure)
        {
            return Result.Failure<string?>(myself.Error!);
        }

        var zone = Blank(myself.Value.TimeZone);
        cache.SetTimeZone(connection, zone);
        return zone;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
