using System.Text.Json;
using System.Text.Json.Nodes;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>Plan 08, tests 10, 12 and 13: issues with their history, the Story Points field, privacy.</summary>
public class IssueHistoryTests
{
    private const string Bot = "557058:f58131cb-b67d-43c7-b30d-6b58d40bd077";
    private const string Olena = "5b10ac8d82e05b22cc7d4ef5";

    private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StubJira FullStub() => new StubJira().WithConnectionBasics().WithProject().WithFields().WithIssueFixtures();

    private static async Task<IReadOnlyList<TrackerIssue>> LoadAll(Harness harness, StubJira stub, params string[] ids)
    {
        var result = await harness.Adapter.GetIssuesWithHistoryAsync(Harness.Connection(stub.Url), "DEMO", ids, Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    private static JsonObject BodyOf(StubJira stub, string path, int index = 0)
        => stub.Requests.Where(request => request.Method == "POST" && request.Path == path).ElementAt(index).BodyJson;

    // ---- The issues of the fixtures

    [Fact]
    public async Task AnIssueWithoutHistory_IsTheCurrentState_Reliable()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issue = (await LoadAll(harness, stub, "10001")).Single();

        issue.ShouldSatisfyAllConditions(
            () => issue.ExternalId.ShouldBe("10001"),
            () => issue.Key.ShouldBe("DEMO-1"),
            () => issue.Changes.ShouldBeEmpty(),
            () => issue.InitialStatus.ShouldBe(new TrackerStatusRef("1", "To Do")),
            () => issue.CurrentStatus.ShouldBe(new TrackerStatusRef("1", "To Do")),
            () => issue.CurrentStatusCategory.ShouldBe(TrackerCategory.ToDo),
            () => issue.StoryPoints.ShouldBe(3m),
            () => issue.InitialStoryPoints.ShouldBe(3m),
            () => issue.OriginalEstimateMinutes.ShouldBe(120),
            () => issue.TimeSpentMinutes.ShouldBeNull(),
            () => issue.Resolution.ShouldBeNull(),
            () => issue.InitialAssigneeId.ShouldBe(Olena, "never reassigned: the assignee of the field has had it since creation"),
            () => issue.BotAccountIds.ShouldBeEmpty(),
            () => issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reliable));
    }

    [Fact]
    public async Task AnIssueWithThreeMoves_HasTheChainTheInitialStatusAndTheOtherFieldsRight()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issue = (await LoadAll(harness, stub, "10002")).Single();

        issue.Changes.Where(change => change.Field == TrackerFields.Status).Select(change => (change.FromId, change.From, change.ToId, change.To))
            .ShouldBe([("1", "To Do", "2", "In Progress"), ("2", "In Progress", "3", "Code Review"), ("3", "Code Review", "6", "Done")]);
        issue.Changes.Select(change => (change.Field, change.AuthorId)).ShouldBe(
        [
            ("status", Olena),
            ("assignee", Olena),
            ("status", Olena),
            ("storyPoints", Olena),
            ("status", Bot),
        ]);
        issue.Changes[^1].At.ShouldBe(new DateTimeOffset(2026, 3, 4, 9, 0, 0, TimeSpan.Zero), "the epoch form of 'created' is read too");
        issue.Changes.Single(change => change.Field == TrackerFields.Assignee).ShouldSatisfyAllConditions(
            change => change.ToId.ShouldBe(Olena),
            change => change.To.ShouldBeNull("the name Jira sends along is dropped"),
            change => change.FromId.ShouldBeNull());
        issue.Changes.Single(change => change.Field == TrackerFields.StoryPoints).ShouldSatisfyAllConditions(
            change => change.FieldId.ShouldBe("customfield_10016"),
            change => change.From.ShouldBe("5"),
            change => change.To.ShouldBe("8"));
        issue.ShouldSatisfyAllConditions(
            () => issue.InitialStatus.ShouldBe(new TrackerStatusRef("1", "To Do")),
            () => issue.InitialStoryPoints.ShouldBe(5m),
            () => issue.StoryPoints.ShouldBe(8m),
            () => issue.InitialAssigneeId.ShouldBeNull("the first assignee change comes from nobody; the assignee field of the issue is not looked at"),
            () => issue.BotAccountIds.ShouldBe([Bot]),
            () => issue.IssueType.ShouldBe("Bug"),
            () => issue.Priority.ShouldBe("High"),
            () => issue.ParentKey.ShouldBe("DEMO-0"),
            () => issue.Components.ShouldBe(["API"]),
            () => issue.Labels.ShouldBe(["backend"]),
            () => issue.Resolution.ShouldBe("Done"),
            () => issue.OriginalEstimateMinutes.ShouldBe(90),
            () => issue.TimeSpentMinutes.ShouldBe(75),
            () => issue.DescriptionPlain.ShouldBe("The export of a big report fails with a timeout."),
            () => issue.CreatedAt.ShouldBe(new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero)),
            () => issue.UpdatedAt.ShouldBe(new DateTimeOffset(2026, 3, 5, 8, 0, 0, TimeSpan.Zero)),
            () => issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reliable));
    }

    [Fact]
    public async Task AMovedIssue_KeepsEveryChange_EvenOfStatusesTheProjectDoesNotKnow()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issue = (await LoadAll(harness, stub, "10003")).Single();

        issue.Key.ShouldBe("NEW-7");
        issue.InitialStatus.ShouldBe(new TrackerStatusRef("20", "Backlog (old project)"));
        issue.Changes.Select(change => (change.Field, change.FromId, change.ToId)).ShouldBe([("status", "20", "21"), ("status", "21", "6")]);
        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reliable, "the edit of the key is not a followed field, and the chain is whole");
    }

    [Fact]
    public async Task AReopenedIssue_ShowsTheSecondStayInProgress()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issue = (await LoadAll(harness, stub, "10004")).Single();

        issue.Changes.Select(change => (change.FromId, change.ToId)).ShouldBe([("1", "2"), ("2", "6"), ("6", "2"), ("2", "6")]);
        issue.CurrentStatusCategory.ShouldBe(TrackerCategory.Done);
    }

    [Fact]
    public async Task AChangeOfWorkflow_StatusInTheHistoryThatNoLongerExists_IsKept()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issue = (await LoadAll(harness, stub, "10005")).Single();

        issue.Changes.Select(change => (change.ToId, change.To)).ShouldContain(("99", "Legacy QA"));
        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reliable);
    }

    [Fact]
    public async Task TheHistory_IsReadPageByPage_FollowingTheTokens()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issues = await LoadAll(harness, stub, "10001", "10002", "10003", "10004", "10005");

        issues.Count.ShouldBe(5);
        stub.Requests.Where(request => request.Path == "/rest/api/3/changelog/bulkfetch").Select(request => request.BodyJson["nextPageToken"]?.GetValue<string>())
            .ShouldBe([null, "cl-token-2", "cl-token-3"]);
    }

    [Fact]
    public async Task TheSameChangelogTokenAgain_IsABadResponse()
    {
        using var stub = FullStub().OnJson("POST", "/rest/api/3/changelog/bulkfetch", 200, new JsonObject { ["issueChangeLogs"] = new JsonArray(), ["nextPageToken"] = "loop" });
        using var harness = Harness.Create();

        var result = await harness.Adapter.GetIssuesWithHistoryAsync(Harness.Connection(stub.Url), "DEMO", ["10001"], Ct);

        result.Error!.Code.ShouldBe("tracker.bad_response");
        stub.Count("POST", "/rest/api/3/changelog/bulkfetch").ShouldBe(2);
    }

    [Fact]
    public async Task WhenBulkChangelogIsNotThere_TheHistoryIsReadIssueByIssue()
    {
        using var stub = FullStub()
            .OnJson("POST", "/rest/api/3/changelog/bulkfetch", 404, new JsonObject())
            .On("GET", "/rest/api/3/issue/10002/changelog", request =>
            {
                var startAt = int.Parse(System.Text.RegularExpressions.Regex.Match(request.Query, @"startAt=(\d+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var all = Fixtures.Object("changelog-bulkfetch-page1.unverified.json")["issueChangeLogs"]![0]!["changeHistories"]!.AsArray()
                    .Select(history => history!.DeepClone()).ToList();
                var page = all.Skip(startAt).Take(1).ToList();
                return JiraDatasetServer.Json(200, new JsonObject
                {
                    ["startAt"] = startAt,
                    ["maxResults"] = 1,
                    ["total"] = all.Count,
                    ["isLast"] = startAt + page.Count >= all.Count,
                    ["values"] = new JsonArray([.. page]),
                });
            })
            .OnJson("GET", "/rest/api/3/issue/10001/changelog", 404, new JsonObject());
        using var harness = Harness.Create();

        var issues = await LoadAll(harness, stub, "10001", "10002");

        issues.Single(issue => issue.Key == "DEMO-2").Changes.Select(change => change.Field).ShouldBe(["status", "assignee"]);
        issues.Single(issue => issue.Key == "DEMO-1").Changes.ShouldBeEmpty("an issue that has gone has no history");
        stub.Count("GET", "/rest/api/3/issue/10002/changelog").ShouldBe(2);
    }

    [Fact]
    public async Task AFailureOfTheChangelog_OtherThanNotFound_IsReported_NotHidden()
    {
        using var stub = FullStub().OnJson("POST", "/rest/api/3/changelog/bulkfetch", 500, new JsonObject());
        using var harness = Harness.Create();

        var result = await harness.Adapter.GetIssuesWithHistoryAsync(Harness.Connection(stub.Url), "DEMO", ["10002"], Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
    }

    // ---- Batches and errors

    [Theory]
    [InlineData(50, new[] { 50, 50, 20 })]
    [InlineData(100, new[] { 100, 20 })]
    [InlineData(7, new[] { 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 1 })]
    public async Task ManyIds_AreAskedForInBatches(int batchSize, int[] expectedSizes)
    {
        using var stub = new StubJira().WithProject().WithFields().WithPlainIssues();
        using var harness = Harness.Create(options => options.IssueBatchSize = batchSize);
        var ids = Enumerable.Range(20001, 120).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        var issues = await LoadAll(harness, stub, ids);

        issues.Count.ShouldBe(120);
        stub.Requests.Where(request => request.Path == "/rest/api/3/issue/bulkfetch").Select(request => request.BodyJson["issueIdsOrKeys"]!.AsArray().Count).ShouldBe(expectedSizes);
        stub.Count("POST", "/rest/api/3/changelog/bulkfetch").ShouldBe(expectedSizes.Length, "the history of a batch is read right after the batch");
    }

    [Fact]
    public async Task DuplicateIds_AreAskedForOnce()
    {
        using var stub = new StubJira().WithProject().WithFields().WithPlainIssues();
        using var harness = Harness.Create();

        var issues = await LoadAll(harness, stub, "5", "5", " 5 ", "6");

        issues.Count.ShouldBe(2);
        BodyOf(stub, "/rest/api/3/issue/bulkfetch")["issueIdsOrKeys"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task NoIds_NoRequestsBeyondTheProjectCheck()
    {
        using var stub = new StubJira().WithProject();
        using var harness = Harness.Create();

        (await LoadAll(harness, stub)).ShouldBeEmpty();
        stub.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AnIssueThatStaysInIssueErrors_IsSkipped_AfterOneNewTry_AndTheOthersAreReturned()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issues = await LoadAll(harness, stub, "10001", "10666", "10002");

        issues.Select(issue => issue.Key).Order().ShouldBe(["DEMO-1", "DEMO-2"]);
        stub.Requests.Where(request => request.Path == "/rest/api/3/issue/bulkfetch").Select(request => request.BodyJson["issueIdsOrKeys"]!.AsArray().Count).ShouldBe([3, 1]);
        harness.Logs.Records.ShouldContain(record => record.Contains("jira.issue_errors: 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnIssueInIssueErrorsThatCameAfterAllOnTheSecondTry_IsReturned()
    {
        var calls = 0;
        using var stub = FullStub().On("POST", "/rest/api/3/issue/bulkfetch", request =>
        {
            var asked = request.BodyJson["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
            var first = Interlocked.Increment(ref calls) == 1;
            var issues = Fixtures.Object(Stubs.IssueFixture)["issues"]!.AsArray().Where(issue => asked.Contains(issue!["id"]!.GetValue<string>()) && !(first && issue["id"]!.GetValue<string>() == "10002"));
            var errors = first ? new JsonArray(new JsonObject { ["issueId"] = "10002" }) : new JsonArray();
            return JiraDatasetServer.Json(200, new JsonObject { ["issues"] = new JsonArray([.. issues.Select(issue => issue!.DeepClone())]), ["issueErrors"] = errors });
        });
        using var harness = Harness.Create();

        var issues = await LoadAll(harness, stub, "10001", "10002");

        issues.Select(issue => issue.Key).Order().ShouldBe(["DEMO-1", "DEMO-2"]);
    }

    [Fact]
    public async Task AnIssueMissingRequiredFields_IsABadResponse()
    {
        using var stub = new StubJira().WithProject().WithFields()
            .OnJson("POST", "/rest/api/3/issue/bulkfetch", 200, new JsonObject { ["issues"] = new JsonArray(new JsonObject { ["id"] = "1", ["key"] = "DEMO-1", ["fields"] = new JsonObject() }) })
            .OnJson("POST", "/rest/api/3/changelog/bulkfetch", 200, new JsonObject { ["issueChangeLogs"] = new JsonArray() });
        using var harness = Harness.Create();

        var result = await harness.Adapter.GetIssuesWithHistoryAsync(Harness.Connection(stub.Url), "DEMO", ["1"], Ct);

        result.Error!.Code.ShouldBe("tracker.bad_response");
    }

    [Fact]
    public async Task GetIssuesWithHistory_UnknownProject_IsNotFound_WithoutAnyRead()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/project/NOPE", 404, new JsonObject());
        using var harness = Harness.Create();

        var result = await harness.Adapter.GetIssuesWithHistoryAsync(Harness.Connection(stub.Url), "NOPE", ["1"], Ct);

        result.Error!.Code.ShouldBe("tracker.not_found");
        stub.Count("POST", "/rest/api/3/issue/bulkfetch").ShouldBe(0);
    }

    // ---- By key

    [Fact]
    public async Task GetIssueByKey_AsksByTheKey_AndFindsIt()
    {
        using var stub = FullStub().On("POST", "/rest/api/3/issue/bulkfetch", request =>
        {
            request.BodyJson["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldBe(["demo-2"]);
            return JiraDatasetServer.Json(200, new JsonObject { ["issues"] = new JsonArray(Fixtures.Object(Stubs.IssueFixture)["issues"]![1]!.DeepClone()), ["issueErrors"] = new JsonArray() });
        });
        using var harness = Harness.Create();

        var result = await harness.Adapter.GetIssueByKeyAsync(Harness.Connection(stub.Url), "DEMO", " demo-2 ", Ct);

        result.Value!.Key.ShouldBe("DEMO-2");
        result.Value.Changes.Count.ShouldBe(5);
    }

    [Fact]
    public async Task GetIssueByKey_NoSuchIssue_IsOkWithNothing()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var result = await harness.Adapter.GetIssueByKeyAsync(Harness.Connection(stub.Url), "DEMO", "DEMO-404", Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBeNull();
    }

    [Fact]
    public async Task GetIssueByKey_AKeyThatNowBelongsToAnotherProject_IsNotThisProjects()
    {
        using var stub = FullStub().On("POST", "/rest/api/3/issue/bulkfetch", _ =>
            JiraDatasetServer.Json(200, new JsonObject { ["issues"] = new JsonArray(Fixtures.Object(Stubs.IssueFixture)["issues"]![2]!.DeepClone()), ["issueErrors"] = new JsonArray() }));
        using var harness = Harness.Create();

        var result = await harness.Adapter.GetIssueByKeyAsync(Harness.Connection(stub.Url), "DEMO", "OLD-3", Ct);

        result.Value.ShouldBeNull();
    }

    [Fact]
    public async Task GetIssueByKey_ABlankKey_IsNothing_WithoutARead()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var result = await harness.Adapter.GetIssueByKeyAsync(Harness.Connection(stub.Url), "DEMO", "  ", Ct);

        result.Value.ShouldBeNull();
        stub.Count("POST", "/rest/api/3/issue/bulkfetch").ShouldBe(0);
    }

    // ---- Story points (test 12)

    [Fact]
    public async Task StoryPointsField_IsFoundByName_AndUsedInBothRequests_TheHistoryAskingForExactlyTenFields()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issue = (await LoadAll(harness, stub, "10002")).Single();

        issue.StoryPoints.ShouldBe(8m);
        var fields = BodyOf(stub, "/rest/api/3/issue/bulkfetch")["fields"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        var fieldIds = BodyOf(stub, "/rest/api/3/changelog/bulkfetch")["fieldIds"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
        fields.ShouldContain("customfield_10016", "the estimate is preferred to the older 'Story Points' (customfield_10024)");
        fields.ShouldNotContain("customfield_10024");
        fieldIds.Count.ShouldBe(10);
        fieldIds.ShouldContain("customfield_10016");
        fieldIds.ShouldBe(["status", "assignee", "summary", "description", "labels", "components", "issuetype", "priority", "resolution", "customfield_10016"]);
    }

    [Fact]
    public async Task TheFieldList_IsReadOnceForTheSite()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        await LoadAll(harness, stub, "10001");
        await LoadAll(harness, stub, "10002");

        stub.Count("GET", "/rest/api/3/field").ShouldBe(1);
    }

    [Fact]
    public async Task WithoutAStoryPointsField_StoryPointsAreNull_AndTheImportDoesNotFail()
    {
        using var stub = FullStub().OnJson("GET", "/rest/api/3/field", 200, new JsonArray(new JsonObject { ["id"] = "summary", ["name"] = "Summary", ["schema"] = new JsonObject { ["type"] = "string" } }));
        using var harness = Harness.Create();

        var issue = (await LoadAll(harness, stub, "10002")).Single();

        issue.StoryPoints.ShouldBeNull();
        issue.InitialStoryPoints.ShouldBeNull();
        issue.Changes.ShouldNotContain(change => change.Field == TrackerFields.StoryPoints, "without the field the history is not asked for it, and an item that arrives anyway is not Story Points");
        BodyOf(stub, "/rest/api/3/changelog/bulkfetch")["fieldIds"]!.AsArray().Count.ShouldBe(9);
        BodyOf(stub, "/rest/api/3/issue/bulkfetch")["fields"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldNotContain(field => field.StartsWith("customfield_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheConfiguredStoryPointsField_OverridesTheSearch_AndNoFieldListIsRead()
    {
        using var stub = FullStub();
        using var harness = Harness.Create(options => options.StoryPointsFieldId = "customfield_10024");

        await LoadAll(harness, stub, "10002");

        stub.Count("GET", "/rest/api/3/field").ShouldBe(0);
        BodyOf(stub, "/rest/api/3/issue/bulkfetch")["fields"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldContain("customfield_10024");
    }

    [Fact]
    public async Task OfThePeopleFields_OnlyTheAssigneeIsAskedFor()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        await LoadAll(harness, stub, "10001");

        BodyOf(stub, "/rest/api/3/issue/bulkfetch")["fields"]!.AsArray().Select(node => node!.GetValue<string>())
            .Intersect(["creator", "reporter"]).ShouldBeEmpty();
        BodyOf(stub, "/rest/api/3/issue/bulkfetch")["fields"]!.AsArray().Select(node => node!.GetValue<string>()).ShouldContain("assignee");
        BodyOf(stub, "/rest/api/3/issue/bulkfetch").ContainsKey("expand").ShouldBeFalse("expand=changelog gives a history cut off at 40 entries");
    }

    // ---- Privacy (test 13)

    [Fact]
    public async Task NoNameOrEmailAddress_ReachesTheModel_OrTheLog()
    {
        using var stub = FullStub();
        using var harness = Harness.Create();

        var issues = await LoadAll(harness, stub, "10001", "10002", "10003", "10004", "10005");
        var model = JsonSerializer.Serialize(issues, WebOptions);

        string[] personal = ["Olena", "Kovalenko", "Taras", "Bondar", "Automation for Jira", "@example.com", "olena.", "taras."];
        foreach (var text in personal)
        {
            model.ShouldNotContain(text, Case.Insensitive);
            foreach (var record in harness.Logs.Records)
            {
                record.ShouldNotContain(text, Case.Insensitive);
            }
        }

        // And of the issue itself only ids reach the log: no summary, no description.
        foreach (var record in harness.Logs.Records)
        {
            record.ShouldNotContain("Export fails");
            record.ShouldNotContain("timeout");
            record.ShouldNotContain("Authorization");
        }

        harness.Logs.Records.ShouldNotBeEmpty();
    }

    [Fact]
    public void TheModel_HasNoPlaceForAPersonsName()
    {
        var names = typeof(TrackerIssue).GetProperties().Select(property => property.Name)
            .Concat(typeof(TrackerChange).GetProperties().Select(property => property.Name));

        names.ShouldNotContain(name => name.Contains("DisplayName", StringComparison.OrdinalIgnoreCase) || name.Contains("Email", StringComparison.OrdinalIgnoreCase));
    }

    // ---- Persons (plan 10)

    [Fact]
    public async Task FindPersons_MapsTheUsers_LeavesOutTheInactive_MarksTheApps_InAStableOrder()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/user/search", 200, Fixtures.Items("user-search.unverified.json"));
        using var harness = Harness.Create();

        var result = await harness.Adapter.FindPersonsAsync(Harness.Connection(stub.Url), "  Olena ", Ct);
        result.Value.ShouldBe(
            new TrackerPersonHit[]
            {
                new(Bot, "Olena Automation for Jira", true),
                new("5b10ac8d82e05b22cc7d4ef6", "Olena Bondar", false),
                new(Olena, "Olena Kovalenko", false),
            });
        stub.Requests.Single().Query.ShouldBe("?query=Olena&maxResults=50");
    }

    [Fact]
    public async Task FindPersons_AtMostTwenty()
    {
        var many = new JsonArray([.. Enumerable.Range(1, 60).Select(n => (JsonNode)new JsonObject { ["accountId"] = $"acc-{n:D3}", ["displayName"] = $"Person {n:D3}", ["active"] = true, ["accountType"] = "atlassian" })]);
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/user/search", 200, many);
        using var harness = Harness.Create();

        var result = await harness.Adapter.FindPersonsAsync(Harness.Connection(stub.Url), "Person", Ct);

        result.Value.Count.ShouldBe(20);
        result.Value[0].ExternalAccountId.ShouldBe("acc-001");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a")]
    [InlineData(" a ")]
    public async Task FindPersons_ATooShortQuery_FindsNobody_WithoutARequest(string query)
    {
        using var stub = new StubJira();
        using var harness = Harness.Create();

        var result = await harness.Adapter.FindPersonsAsync(Harness.Connection(stub.Url), query, Ct);

        result.Value.ShouldBeEmpty();
        stub.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task FindPersons_WithoutThePermission_IsPermissionDenied()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/user/search", 403, new JsonObject());
        using var harness = Harness.Create();

        var result = await harness.Adapter.FindPersonsAsync(Harness.Connection(stub.Url), "Olena", Ct);

        result.Error!.Code.ShouldBe("tracker.permission_denied");
    }

    [Fact]
    public async Task FindPersons_NeitherTheQueryNorTheNames_AreLogged()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/user/search", 200, Fixtures.Items("user-search.unverified.json"));
        using var harness = Harness.Create();

        await harness.Adapter.FindPersonsAsync(Harness.Connection(stub.Url), "Olena", Ct);

        harness.Logs.Records.ShouldNotBeEmpty();
        harness.Logs.Records.ShouldAllBe(record => !record.Contains("Olena", StringComparison.OrdinalIgnoreCase) && !record.Contains("Kovalenko", StringComparison.OrdinalIgnoreCase));
    }
}
