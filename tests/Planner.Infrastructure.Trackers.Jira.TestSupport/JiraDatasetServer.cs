using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using WireMock.Types;
using WireMock.Util;

namespace Planner.Infrastructure.Trackers.Jira.TestSupport;

/// <summary>
/// A WireMock server that behaves like Jira Cloud for the issues of an <see cref="IFakeDataSource"/>: the endpoints of plan 08 (8.3–8.5),
/// paged as Jira pages them, with the failure scenarios chosen by the e-mail of the connection's credentials (<c>rejected@…</c>, <c>forbidden@…</c>,
/// <c>denied@…</c>, <c>down@…</c>, <c>ratelimited@…</c>). It is a hand-written model of the documentation, not a recording: the points where it
/// may differ from a live site are the <b>verify</b> items of docs/jira-smoke.md.
/// </summary>
public sealed partial class JiraDatasetServer : IDisposable
{
    public const string ValidEmail = "planner@example.com";
    public const string ValidToken = "tok-secret-0123456789";
    public const string RejectedEmail = "rejected@example.com";
    public const string ForbiddenEmail = "forbidden@example.com";
    public const string DeniedEmail = "denied@example.com";
    public const string DownEmail = "down@example.com";
    public const string RateLimitedEmail = "ratelimited@example.com";

    /// <summary>The issues whose history one <c>changelog/bulkfetch</c> answer holds at most, so that the adapter has to follow a token.</summary>
    public const int ChangelogPageSize = 40;

    /// <summary>The open issues one page of <c>search/jql</c> holds at most, so that the adapter has to follow the token to reach an offset.</summary>
    public const int BacklogPageSize = 8;

    private static readonly TimeZoneInfo UserZone = TimeZoneInfo.FindSystemTimeZoneById(JiraDatasetRenderer.TimeZone);

    private readonly WireMockServer _server;
    private readonly IReadOnlyList<FakeProjectData> _projects;
    private readonly Dictionary<string, (int Index, FakeProjectData Project, Planner.Application.Abstractions.Trackers.Models.TrackerIssue Issue)> _byJiraId = [];
    private readonly Dictionary<string, string> _jiraIdByKey = new(StringComparer.OrdinalIgnoreCase);

    private JiraDatasetServer(IFakeDataSource source)
    {
        _projects = source.Projects;

        for (var index = 0; index < _projects.Count; index++)
        {
            foreach (var issue in _projects[index].AllIssues)
            {
                var id = JiraDatasetRenderer.JiraId(index, issue.ExternalId);
                _byJiraId[id] = (index, _projects[index], issue);
                _jiraIdByKey[issue.Key] = id;
            }
        }

        _server = WireMockServer.Start();
        _server.Given(Request.Create().WithPath("/*").UsingAnyMethod())
            .AtPriority(1000)
            .RespondWith(Response.Create().WithCallback(request => Handle(request)));
    }

    /// <summary>The underlying server, for a test that adds stubs of its own (they win over the dataset: lower priority number).</summary>
    public WireMockServer Server => _server;

    public string Url => _server.Url!;

    public static JiraDatasetServer Start(IFakeDataSource? source = null) => new(source ?? StandardFakeDataSource.Instance);

    public ConnectionInfo Connection(string email = ValidEmail, string token = ValidToken)
        => new(TrackerType.Jira, Url, null, new ApiTokenCredentials(email, token));

    /// <summary>The Jira id of a demo issue (the ids of the second project are shifted).</summary>
    public string JiraIdOf(string issueKey) => _jiraIdByKey[issueKey];

    public void Dispose() => _server.Dispose();

    // ---- Routing

    private WireMock.ResponseMessage Handle(WireMock.IRequestMessage request)
    {
        var path = request.Path.TrimEnd('/');
        var method = request.Method.ToUpperInvariant();

        if (path == "/_edge/tenant_info" && method == "GET")
        {
            return Json(200, new JsonObject { ["cloudId"] = "11111111-2222-3333-4444-555555555555" });
        }

        if (Scenario(request) is { } failure)
        {
            return failure;
        }

        return (method, path) switch
        {
            ("GET", "/rest/api/3/myself") => Json(200, JiraDatasetRenderer.User("acc-user", "Planner User", isBot: false)),
            ("GET", "/rest/api/3/serverInfo") => Json(200, new JsonObject { ["baseUrl"] = Url, ["serverTitle"] = "Jira Mock Site", ["deploymentType"] = "Cloud" }),
            ("GET", "/rest/api/3/field") => Json(200, JiraDatasetRenderer.Fields()),
            ("GET", "/rest/api/3/project/search") => ProjectSearch(request),
            ("GET", "/rest/api/3/user/search") => UserSearch(request),
            ("POST", "/rest/api/3/search/jql") => SearchJql(request),
            ("POST", "/rest/api/3/issue/bulkfetch") => BulkFetch(request),
            ("POST", "/rest/api/3/changelog/bulkfetch") => ChangelogBulkFetch(request),
            _ => CreateRoutes(request, method, path),
        };
    }

    private WireMock.ResponseMessage ProjectRoutes(string method, string path)
    {
        var match = ProjectPath().Match(path);
        if (method != "GET" || !match.Success)
        {
            return Json(404, new JsonObject { ["errorMessages"] = new JsonArray("Not found in the mock") });
        }

        var project = _projects.FirstOrDefault(candidate => string.Equals(candidate.Key, Uri.UnescapeDataString(match.Groups["key"].Value), StringComparison.Ordinal));
        if (project is null)
        {
            return Json(404, new JsonObject { ["errorMessages"] = new JsonArray("No project could be found") });
        }

        return Json(200, JiraDatasetRenderer.Project(project));
    }

    /// <summary>The failure of the connection's account, if its e-mail names one. Basic credentials are decoded exactly as a server would.</summary>
    private static WireMock.ResponseMessage? Scenario(WireMock.IRequestMessage request)
    {
        var email = EmailOf(request);

        return email switch
        {
            RejectedEmail => Json(401, new JsonObject { ["message"] = "Client must be authenticated to access this resource." }),
            ForbiddenEmail => Json(403, new JsonObject { ["errorMessages"] = new JsonArray("You do not have permission.") }),
            DeniedEmail => Json(403, new JsonObject { ["message"] = "denied" }, ("X-Seraph-LoginReason", "AUTHENTICATION_DENIED")),
            DownEmail => Json(503, new JsonObject { ["message"] = "Service unavailable" }, ("Retry-After", "0")),
            RateLimitedEmail => Json(429, new JsonObject { ["message"] = "Rate limit exceeded" }, ("Retry-After", "0"), ("RateLimit-Reason", "jira-per-instance")),
            _ => null,
        };
    }

    /// <summary>The e-mail of the Basic credentials of a request, or <c>null</c> if there are none.</summary>
    public static string? EmailOf(WireMock.IRequestMessage request)
    {
        if (!request.Headers!.TryGetValue("Authorization", out var values) || values.FirstOrDefault() is not { } header
            || !header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..]));
            var colon = decoded.IndexOf(':', StringComparison.Ordinal);
            return colon < 0 ? null : decoded[..colon];
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ---- Endpoints

    private WireMock.ResponseMessage ProjectSearch(WireMock.IRequestMessage request)
    {
        var startAt = IntQuery(request, "startAt", 0);
        var maxResults = Math.Clamp(IntQuery(request, "maxResults", 50), 1, 50);
        var page = _projects.Skip(startAt).Take(maxResults).ToList();

        return Json(200, new JsonObject
        {
            ["startAt"] = startAt,
            ["maxResults"] = maxResults,
            ["total"] = _projects.Count,
            ["isLast"] = startAt + page.Count >= _projects.Count,
            ["values"] = new JsonArray([.. page.Select(project => (JsonNode)JiraDatasetRenderer.Project(project))]),
        });
    }

    /// <summary>Jira matches the start of a word of the name; a person who is not active is still listed (the adapter filters).</summary>
    private static WireMock.ResponseMessage UserSearch(WireMock.IRequestMessage request)
    {
        var query = request.Query!.TryGetValue("query", out var values) ? values.FirstOrDefault()?.Trim() ?? string.Empty : string.Empty;

        var people = Roster.People
            .Select(person => (Id: person.ExternalAccountId, Name: person.DisplayName, IsBot: person.IsBot, Active: true))
            .Append((Id: "acc-gone", Name: "Olena Inactive", IsBot: false, Active: false))
            .Where(person => query.Length > 0
                             && person.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                                 .Any(word => word.StartsWith(query, StringComparison.OrdinalIgnoreCase)))
            .Select(person => (JsonNode)JiraDatasetRenderer.User(person.Id, person.Name, person.IsBot, person.Active));

        return Json(200, new JsonArray([.. people]));
    }

    /// <summary>
    /// <c>search/jql</c>: reads the project, the date and the status category out of the JQL the adapter wrote, and answers with the issues in
    /// the order Jira would (oldest update first, ties by key), a page and a token at a time.
    /// </summary>
    private WireMock.ResponseMessage SearchJql(WireMock.IRequestMessage request)
    {
        var body = JsonNode.Parse(request.Body!)!.AsObject();
        var jql = body["jql"]!.GetValue<string>();
        var maxResults = Math.Clamp(body["maxResults"]?.GetValue<int>() ?? 50, 1, 5000);
        var offset = DecodeToken(body["nextPageToken"]?.GetValue<string>());

        var projectMatch = ProjectInJql().Match(jql);
        var project = projectMatch.Success
            ? _projects.FirstOrDefault(candidate => candidate.Key == projectMatch.Groups["key"].Value.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal))
            : null;
        if (project is null)
        {
            return Json(400, new JsonObject { ["errorMessages"] = new JsonArray("The JQL query is bounded by a project that does not exist.") });
        }

        if (jql.Contains("statusCategory != Done", StringComparison.Ordinal))
        {
            return SearchOpen(body, jql, project, maxResults, offset);
        }

        DateTimeOffset? since = null;
        if (UpdatedInJql().Match(jql) is { Success: true } updated)
        {
            var local = DateTime.ParseExact(updated.Groups["at"].Value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            since = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), UserZone), TimeSpan.Zero);
        }

        var wanted = jql.Contains("statusCategory = Done", StringComparison.Ordinal);
        var all = project.Issues
            .Where(issue => !wanted || issue.IsDone)
            .Where(issue => since is null || Minute(issue.UpdatedAt) >= since)
            .OrderBy(issue => issue.UpdatedAt)
            .ThenBy(issue => KeyNumber(issue.Key))
            .ToList();

        var page = all.Skip(offset).Take(maxResults).ToList();
        var index = _projects.ToList().IndexOf(project);
        var last = offset + page.Count >= all.Count;

        var result = new JsonObject
        {
            ["issues"] = new JsonArray([.. page.Select(issue => (JsonNode)new JsonObject
            {
                ["id"] = JiraDatasetRenderer.JiraId(index, issue.ExternalId),
                ["fields"] = new JsonObject { ["updated"] = JiraDatasetRenderer.Stamp(issue.UpdatedAt) },
            })]),
            ["isLast"] = last,
        };
        if (!last)
        {
            result["nextPageToken"] = EncodeToken(offset + page.Count);
        }

        return Json(200, result);
    }

    /// <summary>
    /// The search of the open issues (plan 17): the sprint clause, the words of <c>summary ~</c> (all of them, in any case) and the order by
    /// Rank or by creation; only the asked fields, a page and a token at a time.
    /// </summary>
    private WireMock.ResponseMessage SearchOpen(JsonObject body, string jql, FakeProjectData project, int maxResults, int offset)
    {
        var backlog = project.Backlog;
        var sprintOnly = jql.Contains("sprint in openSprints()", StringComparison.Ordinal);
        var words = SummaryInJql().Match(jql) is { Success: true } summary
            ? summary.Groups["words"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            : [];
        var rank = backlog.Ranking.Select((key, position) => (key, position)).ToDictionary(item => item.key, item => item.position, StringComparer.Ordinal);

        var open = project.AllIssues
            .Where(issue => !issue.IsDone)
            .Where(issue => !sprintOnly || backlog.SprintKeys.Contains(issue.Key))
            .Where(issue => words.All(word => issue.Summary.Contains(word, StringComparison.OrdinalIgnoreCase)));
        var ordered = jql.EndsWith("ORDER BY Rank ASC", StringComparison.Ordinal)
            ? open.OrderBy(issue => rank.GetValueOrDefault(issue.Key, int.MaxValue)).ThenBy(issue => KeyNumber(issue.Key)).ToList()
            : open.OrderBy(issue => issue.CreatedAt).ThenBy(issue => KeyNumber(issue.Key)).ToList();

        var page = ordered.Skip(offset).Take(Math.Min(maxResults, BacklogPageSize)).ToList();
        var last = offset + page.Count >= ordered.Count;
        var index = _projects.ToList().IndexOf(project);
        var asked = body["fields"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();

        var issues = new JsonArray();
        foreach (var issue in page)
        {
            var rendered = JiraDatasetRenderer.Issue(index, project, issue);
            var all = rendered["fields"]!.AsObject();
            all["status"]!["name"] = FakeBacklog.StatusOf(issue);
            if (backlog.SprintKeys.Contains(issue.Key))
            {
                all[JiraDatasetRenderer.SprintFieldId] = new JsonArray(
                    new JsonObject { ["id"] = 11, ["name"] = "An earlier sprint", ["state"] = "closed", ["boardId"] = 1 },
                    new JsonObject { ["id"] = 12, ["name"] = backlog.SprintName, ["state"] = "active", ["boardId"] = 1 });
            }

            var fields = new JsonObject();
            foreach (var name in asked)
            {
                if (all.TryGetPropertyValue(name, out var value))
                {
                    fields[name] = value?.DeepClone();
                }
            }

            rendered["fields"] = fields;
            issues.Add(rendered);
        }

        var result = new JsonObject { ["issues"] = issues, ["isLast"] = last };
        if (!last)
        {
            result["nextPageToken"] = EncodeToken(offset + page.Count);
        }

        return Json(200, result);
    }

    private WireMock.ResponseMessage BulkFetch(WireMock.IRequestMessage request)
    {
        var body = JsonNode.Parse(request.Body!)!.AsObject();
        var wanted = body["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        var issues = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var idOrKey in wanted)
        {
            // An id, or a key in any case; what does not exist is simply left out, as Jira does.
            var id = _byJiraId.ContainsKey(idOrKey) ? idOrKey : _jiraIdByKey.GetValueOrDefault(idOrKey);
            if (id is not null && seen.Add(id))
            {
                var (index, project, issue) = _byJiraId[id];
                issues.Add(JiraDatasetRenderer.Issue(index, project, issue));
            }
        }

        return Json(200, new JsonObject { ["issues"] = issues, ["issueErrors"] = new JsonArray() });
    }

    private WireMock.ResponseMessage ChangelogBulkFetch(WireMock.IRequestMessage request)
    {
        var body = JsonNode.Parse(request.Body!)!.AsObject();
        var ids = body["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        var fieldIds = body["fieldIds"]?.AsArray().Select(node => node!.GetValue<string>()).ToList();
        var offset = DecodeToken(body["nextPageToken"]?.GetValue<string>());

        var page = ids.Skip(offset).Take(ChangelogPageSize).ToList();
        var logs = new JsonArray();

        foreach (var id in page)
        {
            if (_byJiraId.TryGetValue(id, out var found))
            {
                // Odd ids write their moments as epoch milliseconds, even ones as texts.
                var epoch = long.Parse(id, CultureInfo.InvariantCulture) % 2 == 1;
                logs.Add(JiraDatasetRenderer.Changelog(found.Index, found.Issue, fieldIds, epoch));
            }
        }

        var result = new JsonObject { ["issueChangeLogs"] = logs };
        if (offset + page.Count < ids.Count)
        {
            result["nextPageToken"] = EncodeToken(offset + page.Count);
        }

        return Json(200, result);
    }

    // ---- Helpers

    public static WireMock.ResponseMessage Json(int status, JsonNode body, params (string Name, string Value)[] headers)
    {
        var message = new WireMock.ResponseMessage
        {
            StatusCode = status,
            BodyData = new BodyData { DetectedBodyType = BodyType.String, BodyAsString = body.ToJsonString() },
        };
        message.AddHeader("Content-Type", "application/json; charset=utf-8");
        foreach (var (name, value) in headers)
        {
            message.AddHeader(name, value);
        }

        return message;
    }

    private static int IntQuery(WireMock.IRequestMessage request, string name, int fallback)
        => request.Query!.TryGetValue(name, out var values) && int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;

    private static string EncodeToken(int offset) => Convert.ToBase64String(Encoding.UTF8.GetBytes("page-after-" + offset.ToString(CultureInfo.InvariantCulture)));

    private static int DecodeToken(string? token)
        => token is null ? 0 : int.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(token))["page-after-".Length..], CultureInfo.InvariantCulture);

    private static DateTimeOffset Minute(DateTimeOffset moment) => new(moment.Year, moment.Month, moment.Day, moment.Hour, moment.Minute, 0, TimeSpan.Zero);

    private static int KeyNumber(string key) => int.Parse(key[(key.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^/rest/api/3/project/(?<key>[^/]+)(?<statuses>/statuses)?$")]
    private static partial Regex ProjectPath();

    [GeneratedRegex("project = \"(?<key>(?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex ProjectInJql();

    [GeneratedRegex("summary ~ \"(?<words>(?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex SummaryInJql();

    [GeneratedRegex("updated >= \"(?<at>\\d{4}-\\d{2}-\\d{2} \\d{2}:\\d{2})\"")]
    private static partial Regex UpdatedInJql();
}
