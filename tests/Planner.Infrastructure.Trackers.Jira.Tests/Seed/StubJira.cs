using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Planner.Infrastructure.Trackers.Jira.Tests.Seed;

/// <summary>
/// An in-memory stand-in of the few endpoints the seed tool calls (no network). It starts with one issue the author "already had",
/// <c>PT2-1</c>. Its answers are made up: they show the tool's behaviour, not what Jira does.
/// </summary>
internal sealed class StubJira : HttpMessageHandler
{
    public const string BaseUrl = "https://seed-tests.atlassian.net";
    public const string Email = "seed.tester@example.test";
    public const string Token = "seed-test-token-0123456789";
    public const string Project = "PT2";

    private static readonly string[] PermissionNames =
        ["BROWSE_PROJECTS", "CREATE_ISSUES", "TRANSITION_ISSUES", "RESOLVE_ISSUES", "WORK_ON_ISSUES", "ADMINISTER_PROJECTS"];

    private static readonly string[] ResolutionNames = ["Done", "Won't Do", "Duplicate", "Cannot Reproduce"];
    private static readonly string[] FieldIds = ["summary", "description", "components", "labels", "timetracking"];

    private readonly Dictionary<string, Issue> _issues = new(StringComparer.Ordinal) { ["PT2-1"] = new() };
    private readonly Dictionary<string, string> _components = new(StringComparer.OrdinalIgnoreCase);
    private int _number = 1;

    /// <summary>Method and path with query of every request, in order.</summary>
    public List<(string Method, string Path, string? Body)> Requests { get; } = [];

    public IEnumerable<(string Method, string Path, string? Body)> Writes => Requests.Where(r => r.Method != "GET");

    public bool TimeTrackingEnabled { get; set; } = true;

    public bool KeepsMarks { get; set; } = true;

    /// <summary>After so many writes every further one is answered 400 (with the credentials quoted in the message).</summary>
    public int? RefuseWritesAfter { get; set; }

    public bool IsProjectAdministrator { get; set; } = true;

    public static Dictionary<string, string> Variables() => new(StringComparer.Ordinal)
    {
        ["JIRA_BASE_URL"] = BaseUrl,
        ["JIRA_EMAIL"] = Email,
        ["JIRA_TOKEN"] = Token,
        ["JIRA_PROJECT"] = Project,
    };

    public int IssueCount => _issues.Count;

    public int DoneCount => _issues.Values.Count(i => i.Done);

    public int WorklogCount => _issues.Values.Sum(i => i.Worklogs);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request.Method.Method, request.RequestUri.PathAndQuery, body));

        if (request.Method == HttpMethod.Post)
        {
            if (RefuseWritesAfter is { } limit && Writes.Count() > limit)
            {
                return Answer(HttpStatusCode.BadRequest, new JsonObject { ["errorMessages"] = new JsonArray($"Refused for {Email} with {Token}") });
            }

            return Write(path, JsonNode.Parse(body!)!);
        }

        return Read(path);
    }

    private HttpResponseMessage Write(string path, JsonNode body)
    {
        if (path == "/rest/api/3/component")
        {
            var id = (100 + _components.Count).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _components[(string)body["name"]!] = id;
            return Answer(HttpStatusCode.Created, new JsonObject { ["id"] = id });
        }

        if (path == "/rest/api/3/issue")
        {
            var key = $"{Project}-{++_number}";
            _issues[key] = new Issue { Mark = KeepsMarks ? (string)body["properties"]![0]!["value"]!["source"]! : null };
            return Answer(HttpStatusCode.Created, new JsonObject { ["key"] = key });
        }

        var parts = path.Split('/');
        var issue = _issues[parts[^2]];
        if (parts[^1] == "worklog")
        {
            issue.Worklogs++;
            issue.Seconds += (int)body["timeSpentSeconds"]!;
            return Answer(HttpStatusCode.Created, new JsonObject { ["id"] = "1" });
        }

        issue.Done = true;
        issue.Resolution = (string?)body["fields"]?["resolution"]?["name"];
        return new HttpResponseMessage(HttpStatusCode.NoContent);
    }

    private HttpResponseMessage Read(string path)
    {
        const string Api = "/rest/api/3/";
        var tail = path[Api.Length..];
        JsonNode? answer = tail switch
        {
            "project/PT2" => new JsonObject { ["key"] = Project, ["projectTypeKey"] = "software", ["style"] = "classic" },
            "project/PT2/components" => new JsonArray([.. _components.Select(c => new JsonObject { ["id"] = c.Value, ["name"] = c.Key })]),
            "mypermissions" => new JsonObject
            {
                ["permissions"] = new JsonObject(PermissionNames
                    .Select(name => KeyValuePair.Create<string, JsonNode?>(name, new JsonObject { ["havePermission"] = name != "ADMINISTER_PROJECTS" || IsProjectAdministrator }))),
            },
            "configuration" => new JsonObject { ["timeTrackingEnabled"] = TimeTrackingEnabled },
            "configuration/timetracking/options" => new JsonObject { ["workingHoursPerDay"] = 8, ["defaultUnit"] = "minute" },
            "issue/createmeta/PT2/issuetypes" => new JsonObject
            {
                ["issueTypes"] = new JsonArray(Type("1", "Bug"), Type("2", "Story"), Type("3", "Task")),
            },
            "resolution/search" => new JsonObject
            {
                ["values"] = new JsonArray([.. ResolutionNames.Select(n => new JsonObject { ["name"] = n })]),
            },
            "search/jql" => new JsonObject
            {
                ["issues"] = new JsonArray([.. _issues.Keys.Select(k => new JsonObject { ["key"] = k })]),
                ["isLast"] = true,
            },
            _ => null,
        };

        if (answer is null && tail.StartsWith("issue/createmeta/PT2/issuetypes/", StringComparison.Ordinal))
        {
            answer = new JsonObject
            {
                ["fields"] = new JsonArray([.. FieldIds.Select(f => new JsonObject { ["fieldId"] = f })]),
            };
        }

        if (answer is null && tail.EndsWith("/transitions", StringComparison.Ordinal))
        {
            answer = new JsonObject
            {
                ["transitions"] = new JsonArray(
                    Transition("11", "To Do", "new"),
                    Transition("31", "Done", "done")),
            };
        }

        if (answer is null && tail.StartsWith("issue/", StringComparison.Ordinal) && _issues.TryGetValue(tail["issue/".Length..], out var issue))
        {
            answer = new JsonObject
            {
                ["fields"] = new JsonObject
                {
                    ["status"] = new JsonObject { ["statusCategory"] = new JsonObject { ["key"] = issue.Done ? "done" : "new" } },
                    ["timespent"] = issue.Seconds == 0 ? null : issue.Seconds,
                },
                ["properties"] = issue.Mark is null ? new JsonObject() : new JsonObject { ["planner.seed"] = new JsonObject { ["source"] = issue.Mark } },
            };
        }

        return answer is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Answer(HttpStatusCode.OK, answer);
    }

    private static JsonObject Type(string id, string name) => new() { ["id"] = id, ["name"] = name, ["subtask"] = false };

    private static JsonObject Transition(string id, string name, string category) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["to"] = new JsonObject { ["name"] = name, ["statusCategory"] = new JsonObject { ["key"] = category } },
        ["fields"] = new JsonObject { ["resolution"] = new JsonObject() },
    };

    private static HttpResponseMessage Answer(HttpStatusCode status, JsonNode body)
        => new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    private sealed class Issue
    {
        public string? Mark { get; init; }

        public bool Done { get; set; }

        public string? Resolution { get; set; }

        public int Worklogs { get; set; }

        public int Seconds { get; set; }
    }
}
