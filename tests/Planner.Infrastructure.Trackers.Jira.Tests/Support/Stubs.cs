using System.Text.Json.Nodes;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests.Support;

/// <summary>The usual routes of a Jira stub, built from the fixtures. A test overrides the ones it is about.</summary>
internal static class Stubs
{
    public const string IssueFixture = "bulkfetch-issues.unverified.json";

    public static StubJira WithConnectionBasics(this StubJira stub)
        => stub
            .OnJson("GET", "/rest/api/3/myself", 200, Fixtures.Json("myself.json"))
            .OnJson("GET", "/rest/api/3/serverInfo", 200, Fixtures.Json("serverinfo.json"))
            .OnJson("GET", "/_edge/tenant_info", 200, Fixtures.Json("tenant-info.unverified.json"));

    public static StubJira WithProject(this StubJira stub, string key = "DEMO")
        => stub.OnJson("GET", $"/rest/api/3/project/{key}", 200, new JsonObject { ["id"] = "10001", ["key"] = key, ["name"] = "Demo Shop" });

    public static StubJira WithFields(this StubJira stub, string fixture = "fields.unverified.json")
        => stub.OnJson("GET", "/rest/api/3/field", 200, Fixtures.Items(fixture));

    /// <summary>
    /// <c>issue/bulkfetch</c> and <c>changelog/bulkfetch</c> answering from the fixtures: the issues asked for, the history in three pages
    /// (tokens <c>cl-token-2</c>, <c>cl-token-3</c>). An id that is not in the fixture is simply absent; <c>10666</c> is reported in <c>issueErrors</c>.
    /// </summary>
    public static StubJira WithIssueFixtures(this StubJira stub)
    {
        var issues = Fixtures.Object(IssueFixture)["issues"]!.AsArray();

        return stub
            .On("POST", "/rest/api/3/issue/bulkfetch", request =>
            {
                var asked = request.BodyJson["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
                var found = issues.Where(issue => asked.Contains(issue!["id"]!.GetValue<string>())).Select(issue => issue!.DeepClone());
                var errors = asked.Where(id => id == "10666").Select(id => (JsonNode)new JsonObject { ["issueId"] = id, ["errorMessage"] = "Could not be fetched" });

                return JiraDatasetServer.Json(200, new JsonObject { ["issues"] = new JsonArray([.. found]), ["issueErrors"] = new JsonArray([.. errors]) });
            })
            .On("POST", "/rest/api/3/changelog/bulkfetch", request =>
            {
                var body = request.BodyJson;
                var asked = body["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                var page = body["nextPageToken"]?.GetValue<string>() switch
                {
                    null => 1,
                    "cl-token-2" => 2,
                    _ => 3,
                };

                var answer = Fixtures.Object($"changelog-bulkfetch-page{page}.unverified.json");
                var logs = answer["issueChangeLogs"]!.AsArray();
                var kept = logs.Where(log => asked.Contains(log!["issueId"]!.GetValue<string>())).Select(log => log!.DeepClone()).ToList();
                answer["issueChangeLogs"] = new JsonArray([.. kept]);
                return JiraDatasetServer.Json(200, answer);
            });
    }

    /// <summary>A minimal issue for the tests that only count requests.</summary>
    public static JsonObject PlainIssue(string id) => new()
    {
        ["id"] = id,
        ["key"] = "DEMO-" + id,
        ["fields"] = new JsonObject
        {
            ["summary"] = "Issue " + id,
            ["issuetype"] = new JsonObject { ["name"] = "Task" },
            ["status"] = new JsonObject { ["id"] = "6", ["name"] = "Done", ["statusCategory"] = new JsonObject { ["key"] = "done" } },
            ["created"] = "2026-03-01T08:00:00.000+0000",
            ["updated"] = "2026-03-02T08:00:00.000+0000",
        },
    };

    /// <summary>Every id asked for exists and has no history.</summary>
    public static StubJira WithPlainIssues(this StubJira stub)
        => stub
            .On("POST", "/rest/api/3/issue/bulkfetch", request =>
            {
                var asked = request.BodyJson["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>());
                return JiraDatasetServer.Json(200, new JsonObject { ["issues"] = new JsonArray([.. asked.Select(id => (JsonNode)PlainIssue(id))]), ["issueErrors"] = new JsonArray() });
            })
            .OnJson("POST", "/rest/api/3/changelog/bulkfetch", 200, new JsonObject { ["issueChangeLogs"] = new JsonArray() });
}
