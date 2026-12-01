using System.Text.Json.Nodes;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Infrastructure.Trackers.Jira.Http;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>Plan 17 (UC-12): what the search of the open issues sends to Jira, what it reads back, and the one-minute cache.</summary>
[Trait("UC", "UC-12")]
public class BacklogTests
{
    private const string ProjectPath = "/rest/api/3/project/DEMO";
    private const string FieldPath = "/rest/api/3/field";
    private const string SearchPath = "/rest/api/3/search/jql";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BacklogQuery Query(
        BacklogScope scope = BacklogScope.Backlog, string? text = null, int offset = 0, int limit = 50)
        => new(scope, text, offset, limit);

    private static JsonObject Issue(int number, JsonNode? sprint = null, int? estimateSeconds = null)
    {
        var fields = new JsonObject
        {
            ["summary"] = $"Task {number}",
            ["description"] = null,
            ["issuetype"] = new JsonObject { ["name"] = "Task" },
            ["components"] = new JsonArray(new JsonObject { ["name"] = "api" }),
            ["labels"] = new JsonArray("one", "two"),
            ["timeoriginalestimate"] = estimateSeconds,
            ["status"] = new JsonObject { ["name"] = "Selected", ["statusCategory"] = new JsonObject { ["key"] = "new" } },
            ["assignee"] = new JsonObject { ["accountId"] = "acc-9", ["displayName"] = "Hidden Person" },
        };
        if (sprint is not null)
        {
            fields[JiraDatasetRenderer.SprintFieldId] = sprint;
        }

        return new JsonObject { ["id"] = (10_000 + number).ToString(System.Globalization.CultureInfo.InvariantCulture), ["key"] = $"DEMO-{number}", ["fields"] = fields };
    }

    private static JsonObject Page(IEnumerable<int> numbers, string? next = null)
    {
        var page = new JsonObject { ["issues"] = new JsonArray([.. numbers.Select(number => (JsonNode)Issue(number))]), ["isLast"] = next is null };
        if (next is not null)
        {
            page["nextPageToken"] = next;
        }

        return page;
    }

    private static StubJira Site(string projectType = "software", JsonArray? fields = null)
        => new StubJira()
            .OnJson("GET", ProjectPath, 200, new JsonObject { ["id"] = "1", ["key"] = "DEMO", ["name"] = "Demo", ["projectTypeKey"] = projectType })
            .OnJson("GET", FieldPath, 200, fields ?? JiraDatasetRenderer.Fields());

    private static async Task<Result<TrackerBacklogPage>> Search(Harness harness, StubJira jira, BacklogQuery query)
        => await harness.Adapter.SearchOpenIssuesAsync(Harness.Connection(jira.Url), "DEMO", query, Ct);

    [Fact]
    public async Task Search_SendsTheStructuredQuery_AndAsksForNoFieldAboutPeople()
    {
        using var jira = Site().OnJson("POST", SearchPath, 200, Page([1]));
        using var harness = Harness.Create();

        var result = await Search(harness, jira, Query(BacklogScope.ActiveSprint, "Export \"CSV\""));

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        var body = jira.Requests.Single(request => request.Path == SearchPath).BodyJson;
        body["jql"]!.GetValue<string>().ShouldBe(
            "project = \"DEMO\" AND statusCategory != Done AND sprint in openSprints() AND summary ~ \"export csv\" ORDER BY Rank ASC");
        body["maxResults"]!.GetValue<int>().ShouldBe(100);
        body.ContainsKey("nextPageToken").ShouldBeFalse();
        body["fields"]!.AsArray().Select(field => field!.GetValue<string>()).ShouldBe(
            ["summary", "description", "issuetype", "components", "labels", "timeoriginalestimate", "status", JiraDatasetRenderer.SprintFieldId]);
    }

    [Fact]
    public async Task Search_MapsTheCurrentFields_TheEstimateInMinutes_AndTheRunningSprint()
    {
        var sprints = new JsonArray(
            new JsonObject { ["name"] = "Old", ["state"] = "closed" },
            new JsonObject { ["name"] = "Next", ["state"] = "future" },
            new JsonObject { ["name"] = "Now", ["state"] = "ACTIVE" });
        var planned = new JsonArray(new JsonObject { ["name"] = "Next", ["state"] = "future" });
        var closed = new JsonArray(new JsonObject { ["name"] = "Old", ["state"] = "closed" });
        using var jira = Site().OnJson("POST", SearchPath, 200, new JsonObject
        {
            ["issues"] = new JsonArray(Issue(1, sprints, 5400), Issue(2, planned), Issue(3, closed), Issue(4)),
            ["isLast"] = true,
        });
        using var harness = Harness.Create();

        var issues = (await Search(harness, jira, Query())).Value.Issues;

        issues.Select(issue => issue.SprintName).ShouldBe(["Now", "Next", null, null]);
        var first = issues[0];
        first.Key.ShouldBe("DEMO-1");
        first.Summary.ShouldBe("Task 1");
        first.IssueType.ShouldBe("Task");
        first.Components.ShouldBe(["api"]);
        first.Labels.ShouldBe(["one", "two"]);
        first.OriginalEstimateMinutes.ShouldBe(90);
        first.DescriptionPlain.ShouldBeEmpty();
        first.Status.ShouldBe("Selected");
        first.Position.ShouldBe(1);
        issues[1].OriginalEstimateMinutes.ShouldBeNull();
        string.Join(' ', issues).ShouldNotContain("Hidden Person");
    }

    [Fact]
    public async Task Search_AnOffsetBeyondTheFirstPage_FollowsTheTokens_AndStopsWhenItHasEnough()
    {
        var page = 0;
        using var jira = Site().On("POST", SearchPath, _ => Interlocked.Increment(ref page) switch
        {
            1 => JiraDatasetServer.Json(200, Page([1, 2, 3], "t2")),
            2 => JiraDatasetServer.Json(200, Page([4, 5, 6], "t3")),
            _ => JiraDatasetServer.Json(200, Page([7, 8, 9], "t4")),
        });
        using var harness = Harness.Create();

        var result = (await Search(harness, jira, Query(offset: 3, limit: 2))).Value;

        result.Issues.Select(issue => (issue.Key, issue.Position)).ShouldBe([("DEMO-4", 4), ("DEMO-5", 5)]);
        result.HasMore.ShouldBeTrue();
        var requests = jira.Requests.Where(request => request.Path == SearchPath).ToList();
        requests.Count.ShouldBe(2, "six issues are enough for offset 3, limit 2");
        requests[1].BodyJson["nextPageToken"]!.GetValue<string>().ShouldBe("t2");
    }

    [Theory]
    [InlineData(0, 3, 3, false)]
    [InlineData(0, 2, 2, true)]
    [InlineData(2, 5, 1, false)]
    [InlineData(5, 5, 0, false)]
    public async Task Search_HasMore_SaysWhetherThereAreFurtherIssues(int offset, int limit, int count, bool hasMore)
    {
        using var jira = Site().OnJson("POST", SearchPath, 200, Page([1, 2, 3]));
        using var harness = Harness.Create();

        var result = (await Search(harness, jira, Query(offset: offset, limit: limit))).Value;

        result.Issues.Count.ShouldBe(count);
        result.HasMore.ShouldBe(hasMore);
    }

    [Fact]
    public async Task Search_AnEmptyBacklog_IsAnEmptyPage()
    {
        using var jira = Site().OnJson("POST", SearchPath, 200, Page([]));
        using var harness = Harness.Create();

        var result = (await Search(harness, jira, Query())).Value;

        result.Issues.ShouldBeEmpty();
        result.HasMore.ShouldBeFalse();
    }

    [Fact]
    public async Task Search_TheSameTokenAgain_IsABadResponse()
    {
        using var jira = Site().OnJson("POST", SearchPath, 200, Page([1], "again"));
        using var harness = Harness.Create();

        var result = await Search(harness, jira, Query());

        result.Error.ShouldNotBeNull().Code.ShouldBe(TrackerErrors.BadResponseCode);
    }

    [Theory]
    [InlineData("business")]
    [InlineData("service_desk")]
    public async Task Search_ActiveSprintOfAProjectWithoutSprints_IsRefusedWithoutASearch(string projectType)
    {
        using var jira = Site(projectType).OnJson("POST", SearchPath, 200, Page([1]));
        using var harness = Harness.Create();

        var result = await Search(harness, jira, Query(BacklogScope.ActiveSprint));

        result.Error.ShouldNotBeNull().Code.ShouldBe(TrackerErrors.SprintScopeUnsupportedCode);
        jira.Count("POST", SearchPath).ShouldBe(0);
    }

    [Fact]
    public async Task Search_ASiteWithoutJiraSoftware_HasNoSprints_AndOrdersByCreation()
    {
        var fields = new JsonArray(new JsonObject { ["id"] = "summary", ["name"] = "Summary", ["schema"] = new JsonObject { ["type"] = "string" } });
        using var jira = Site("business", fields).OnJson("POST", SearchPath, 200, Page([1]));
        using var harness = Harness.Create();

        var sprint = await Search(harness, jira, Query(BacklogScope.ActiveSprint));
        var backlog = await Search(harness, jira, Query());

        sprint.Error.ShouldNotBeNull().Code.ShouldBe(TrackerErrors.SprintScopeUnsupportedCode);
        backlog.IsSuccess.ShouldBeTrue(backlog.Error?.Code);
        var body = jira.Requests.Single(request => request.Path == SearchPath).BodyJson;
        body["jql"]!.GetValue<string>().ShouldEndWith("ORDER BY created ASC, key ASC");
        body["fields"]!.AsArray().Count.ShouldBe(7);
    }

    [Fact]
    public async Task Search_ATextWithoutAWord_FindsNothing_WithoutASearch()
    {
        using var jira = Site().OnJson("POST", SearchPath, 200, Page([1]));
        using var harness = Harness.Create();

        var result = (await Search(harness, jira, Query(text: "*** \"\""))).Value;

        result.Issues.ShouldBeEmpty();
        jira.Count("POST", SearchPath).ShouldBe(0);
    }

    [Theory]
    [InlineData(401, TrackerErrors.CredentialsRejectedCode)]
    [InlineData(403, TrackerErrors.PermissionDeniedCode)]
    [InlineData(400, TrackerErrors.BadResponseCode)]
    public async Task Search_AFailureOfTheSearch_HasTheAgreedCode_AndIsNotCached(int status, string code)
    {
        using var jira = Site().OnSequence(
            "POST",
            SearchPath,
            () => JiraDatasetServer.Json(status, new JsonObject()),
            () => JiraDatasetServer.Json(200, Page([1])));
        using var harness = Harness.Create();

        var failed = await Search(harness, jira, Query());
        var again = await Search(harness, jira, Query());

        failed.Error.ShouldNotBeNull().Code.ShouldBe(code);
        again.Value.Issues.ShouldHaveSingleItem();
        harness.Service<JiraBacklogCache>().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Search_RateLimited_IsRetried_ThenReportedAsSuch()
    {
        using var jira = Site().OnJson("POST", SearchPath, 429, new JsonObject(), ("Retry-After", "0"));
        using var harness = Harness.Create();

        var result = await Search(harness, jira, Query());

        result.Error.ShouldNotBeNull().Code.ShouldBe(TrackerErrors.RateLimitedCode);
        jira.Count("POST", SearchPath).ShouldBe(4);
    }

    [Fact]
    public async Task Search_TheSamePage_IsKeptForAMinute()
    {
        using var jira = Site().OnJson("POST", SearchPath, 200, Page([1]));
        using var harness = Harness.Create(fakeTime: true);

        await Search(harness, jira, Query(text: "export"));
        harness.Time!.Advance(TimeSpan.FromSeconds(59));
        // The same words in another spelling are the same search.
        var kept = await Search(harness, jira, Query(text: "  EXPORT! "));

        kept.Value.Issues.ShouldHaveSingleItem();
        jira.Count("POST", SearchPath).ShouldBe(1);
        jira.Count("GET", ProjectPath).ShouldBe(1);

        harness.Time.Advance(TimeSpan.FromSeconds(2));
        await Search(harness, jira, Query(text: "export"));

        jira.Count("POST", SearchPath).ShouldBe(2);
    }

    [Fact]
    public async Task Search_AnotherPageScopeTextOrAccount_IsNotAnsweredFromTheCache()
    {
        using var jira = Site().OnJson("POST", SearchPath, 200, Page([1]));
        using var harness = Harness.Create(fakeTime: true);

        await Search(harness, jira, Query());
        await Search(harness, jira, Query(offset: 1));
        await Search(harness, jira, Query(limit: 10));
        await Search(harness, jira, Query(BacklogScope.ActiveSprint));
        await Search(harness, jira, Query(text: "export"));
        await harness.Adapter.SearchOpenIssuesAsync(Harness.Connection(jira.Url, email: "other@example.com"), "DEMO", Query(), Ct);
        // The same account with a replaced token: what the old one read is not given to the new one.
        await harness.Adapter.SearchOpenIssuesAsync(Harness.Connection(jira.Url, token: "another-token"), "DEMO", Query(), Ct);

        jira.Count("POST", SearchPath).ShouldBe(7);
    }

    [Fact]
    public async Task Search_LogsNoTextAndNoSecret()
    {
        using var jira = Site().OnJson("POST", SearchPath, 200, Page([1]));
        using var harness = Harness.Create();

        await Search(harness, jira, Query(text: "confidentialwords"));

        var logs = string.Join('\n', harness.Logs.Records);
        logs.ShouldNotBeEmpty();
        logs.ShouldNotContain("confidentialwords");
        logs.ShouldNotContain("Task 1");
        logs.ShouldNotContain("tok-secret");
    }

    [Fact]
    public void Cache_HoldsABoundedNumberOfPages_AndDropsTheExpiredOnes()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var cache = new JiraBacklogCache(time);
        var page = new TrackerBacklogPage([], false);

        for (var i = 0; i < JiraBacklogCache.MaxEntries + 20; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(1));
            cache.Set($"key-{i}", page);
        }

        cache.Count.ShouldBe(JiraBacklogCache.MaxEntries);
        cache.TryGet("key-0", out _).ShouldBeFalse("the one that expires first goes first");
        cache.TryGet($"key-{JiraBacklogCache.MaxEntries + 19}", out _).ShouldBeTrue();

        time.Advance(JiraBacklogCache.Lifetime);
        cache.Set("fresh", page);

        cache.Count.ShouldBe(1);
    }
}
