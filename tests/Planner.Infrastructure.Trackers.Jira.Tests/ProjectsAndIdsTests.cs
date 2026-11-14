using System.Text.Json.Nodes;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>Plan 08, tests 8 and 9: projects, statuses, and the listing of completed issues.</summary>
public class ProjectsAndIdsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Projects and statuses

    [Fact]
    public async Task ListProjects_FollowsThePages()
    {
        using var stub = new StubJira().On("GET", "/rest/api/3/project/search", request =>
            JiraDatasetServer.Json(200, request.Query.Contains("startAt=2", StringComparison.Ordinal) ? Fixtures.Json("project-search-page2.json") : Fixtures.Json("project-search-page1.json")));
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListProjectsAsync(Harness.Connection(stub.Url), Ct);

        result.Value.ShouldBe(
        [
            new TrackerProject("10001", "DEMO", "Demo Shop"),
            new TrackerProject("10002", "SMALL", "Small Project"),
            new TrackerProject("10003", "OPS", "Operations"),
        ]);
        stub.Requests.Select(request => request.Query).ShouldBe(["?startAt=0&maxResults=50", "?startAt=2&maxResults=50"]);
    }

    [Fact]
    public async Task ListProjects_AnEmptyPage_Ends_EvenWithoutIsLast()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/project/search", 200, new JsonObject { ["values"] = new JsonArray() });
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListProjectsAsync(Harness.Connection(stub.Url), Ct);

        result.Value.ShouldBeEmpty();
        stub.Count("GET", "/rest/api/3/project/search").ShouldBe(1);
    }

    [Fact]
    public async Task ListProjects_AProjectWithoutAKey_IsABadResponse()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/project/search", 200, new JsonObject { ["isLast"] = true, ["values"] = new JsonArray(new JsonObject { ["id"] = "1" }) });
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListProjectsAsync(Harness.Connection(stub.Url), Ct);

        result.Error!.Code.ShouldBe("tracker.bad_response");
    }

    [Fact]
    public async Task ListStatuses_UnitesTheStatusesOfAllIssueTypes_WithoutDuplicates_InTheOrderOfFirstAppearance()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/project/DEMO/statuses", 200, Fixtures.Items("project-statuses.unverified.json"));
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListStatusesAsync(Harness.Connection(stub.Url), "DEMO", Ct);

        result.Value.Select(status => (status.ExternalId, status.Name, status.Category, status.Position, status.InWorkflow)).ShouldBe(
        [
            ("1", "To Do", TrackerCategory.ToDo, (int?)1, true),
            ("2", "In Progress", TrackerCategory.InProgress, 2, true),
            ("6", "Done", TrackerCategory.Done, 3, true),
            ("3", "Code Review", TrackerCategory.InProgress, 4, true),
            ("7", "Triage", TrackerCategory.Unknown, 5, true),
        ]);
    }

    [Fact]
    public async Task ListStatuses_UnknownProject_IsNotFound()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/project/NOPE/statuses", 404, new JsonObject { ["errorMessages"] = new JsonArray("No project could be found with key 'NOPE'.") });
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListStatusesAsync(Harness.Connection(stub.Url), "NOPE", Ct);

        result.Error!.Code.ShouldBe("tracker.not_found");
    }

    [Fact]
    public async Task ListStatuses_TheKeyIsEscapedInThePath()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/project/A/B/statuses", 200, new JsonArray());
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListStatusesAsync(Harness.Connection(stub.Url), "A/B", Ct);

        // WireMock shows the path decoded; that it arrives here at all (and not as a path of its own) is the point of the escaping.
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
    }

    // ---- Completed issues

    private static StubJira SearchStub(StubJira stub)
        => stub.WithConnectionBasics().WithProject()
            .On("POST", "/rest/api/3/search/jql", request =>
                JiraDatasetServer.Json(200, request.BodyJson["nextPageToken"] is null ? Fixtures.Json("search-jql-page1.unverified.json") : Fixtures.Json("search-jql-page2.unverified.json")));

    [Fact]
    public async Task ListCompleted_FollowsTheTokens_AndEndsWithoutOne()
    {
        using var stub = SearchStub(new StubJira());
        using var harness = Harness.Create();
        var connection = Harness.Connection(stub.Url);

        var first = await harness.Adapter.ListCompletedIssueIdsAsync(connection, "DEMO", null, null, Ct);
        var second = await harness.Adapter.ListCompletedIssueIdsAsync(connection, "DEMO", null, first.Value.NextPageToken, Ct);

        first.Value.NextPageToken.ShouldBe("CAEaAggD", "the token of Jira is handed over as it is");
        second.Value.NextPageToken.ShouldBeNull();
        second.Value.Ids.ShouldBe(["10004", "10005"]);
        stub.Requests.Where(request => request.Path.EndsWith("/search/jql", StringComparison.Ordinal)).Select(request => request.BodyJson["nextPageToken"]?.GetValue<string>())
            .ShouldBe([null, "CAEaAggD"]);
    }

    [Fact]
    public async Task ListCompleted_AnIdTwiceInOneAnswer_IsListedOnce_InTheOrderOfTheMoments()
    {
        using var stub = SearchStub(new StubJira());
        using var harness = Harness.Create();

        var page = await harness.Adapter.ListCompletedIssueIdsAsync(Harness.Connection(stub.Url), "DEMO", null, null, Ct);

        page.Value.Ids.ShouldBe(["10002", "10003"]);
    }

    [Fact]
    public async Task ListCompleted_TheQuery_IsBoundedByTheProject_AsksForAtMostAHundred_AndForNothingButTheMoment()
    {
        using var stub = SearchStub(new StubJira());
        using var harness = Harness.Create();

        await harness.Adapter.ListCompletedIssueIdsAsync(Harness.Connection(stub.Url), "DEMO", null, null, Ct);

        var body = stub.Requests.Single(request => request.Path.EndsWith("/search/jql", StringComparison.Ordinal)).BodyJson;
        body["jql"]!.GetValue<string>().ShouldBe("project = \"DEMO\" AND statusCategory = Done ORDER BY updated ASC, key ASC");
        body["maxResults"]!.GetValue<int>().ShouldBeInRange(1, 100);
        body["fields"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldBe(["updated"]);
    }

    [Fact]
    public async Task ListCompleted_TheSameTokenAgain_IsABadResponse()
    {
        using var stub = new StubJira().WithProject()
            .OnJson("POST", "/rest/api/3/search/jql", 200, new JsonObject { ["issues"] = new JsonArray(), ["nextPageToken"] = "same", ["isLast"] = false });
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListCompletedIssueIdsAsync(Harness.Connection(stub.Url), "DEMO", null, "same", Ct);

        result.Error!.Code.ShouldBe("tracker.bad_response");
    }

    [Fact]
    public async Task ListCompleted_UpdatedSince_IsWrittenInTheZoneOfTheUser_AMinuteEarlier_AndTheSurplusIsFilteredOut()
    {
        using var stub = SearchStub(new StubJira());
        using var harness = Harness.Create();
        var since = new DateTimeOffset(2026, 3, 6, 8, 0, 0, TimeSpan.Zero);

        // New York is UTC-5 on 6 March 2026: 03:00, a minute earlier 02:59.
        var page = await harness.Adapter.ListCompletedIssueIdsAsync(Harness.Connection(stub.Url), "DEMO", since, null, Ct);

        stub.Requests.Single(request => request.Path.EndsWith("/search/jql", StringComparison.Ordinal)).BodyJson["jql"]!.GetValue<string>()
            .ShouldContain("AND updated >= \"2026-03-06 02:59\"");
        page.Value.Ids.ShouldBe(["10003"], "10002 was updated on 5 March; the minute taken off must not let it through");
    }

    [Fact]
    public async Task ListCompleted_TheTimeZoneIsAskedForOnce_AndRememberedForTheSite()
    {
        using var stub = SearchStub(new StubJira());
        using var harness = Harness.Create();
        var connection = Harness.Connection(stub.Url);
        var since = new DateTimeOffset(2026, 3, 6, 8, 0, 0, TimeSpan.Zero);

        await harness.Adapter.ListCompletedIssueIdsAsync(connection, "DEMO", since, null, Ct);
        await harness.Adapter.ListCompletedIssueIdsAsync(connection, "DEMO", since, null, Ct);

        stub.Count("GET", "/rest/api/3/myself").ShouldBe(1);
    }

    [Fact]
    public async Task ListCompleted_WithoutUpdatedSince_NeverAsksForTheUser()
    {
        using var stub = SearchStub(new StubJira());
        using var harness = Harness.Create();

        await harness.Adapter.ListCompletedIssueIdsAsync(Harness.Connection(stub.Url), "DEMO", null, null, Ct);

        stub.Count("GET", "/rest/api/3/myself").ShouldBe(0);
    }

    [Fact]
    public async Task ListCompleted_TheProjectIsCheckedOnTheFirstPageOnly()
    {
        using var stub = SearchStub(new StubJira());
        using var harness = Harness.Create();
        var connection = Harness.Connection(stub.Url);

        await harness.Adapter.ListCompletedIssueIdsAsync(connection, "DEMO", null, null, Ct);
        await harness.Adapter.ListCompletedIssueIdsAsync(connection, "DEMO", null, "CAEaAggD", Ct);

        stub.Count("GET", "/rest/api/3/project/DEMO").ShouldBe(1);
    }

    [Fact]
    public async Task ListCompleted_UnknownProject_IsNotFound_WithoutASearch()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/project/NOPE", 404, new JsonObject());
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListCompletedIssueIdsAsync(Harness.Connection(stub.Url), "NOPE", null, null, Ct);

        result.Error!.Code.ShouldBe("tracker.not_found");
        stub.Count("POST", "/rest/api/3/search/jql").ShouldBe(0);
    }

    [Fact]
    public async Task ListCompleted_ATokenThatJiraDoesNotAccept_IsABadResponse()
    {
        using var stub = new StubJira().OnJson("POST", "/rest/api/3/search/jql", 400, new JsonObject { ["errorMessages"] = new JsonArray("Invalid nextPageToken") });
        using var harness = Harness.Create();

        var result = await harness.Adapter.ListCompletedIssueIdsAsync(Harness.Connection(stub.Url), "DEMO", null, "expired", Ct);

        result.Error!.Code.ShouldBe("tracker.bad_response");
    }

    [Fact]
    public async Task ListCompleted_AQuoteInTheKey_CannotBreakOutOfTheString()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/project/A\" OR 1=1", 200, new JsonObject())
            .OnJson("POST", "/rest/api/3/search/jql", 200, new JsonObject { ["issues"] = new JsonArray(), ["isLast"] = true });
        using var harness = Harness.Create();

        await harness.Adapter.ListCompletedIssueIdsAsync(Harness.Connection(stub.Url), "A\" OR 1=1", null, null, Ct);

        stub.Requests.Single(request => request.Method == "POST").BodyJson["jql"]!.GetValue<string>().ShouldStartWith("project = \"A\\\" OR 1=1\" AND");
    }
}
