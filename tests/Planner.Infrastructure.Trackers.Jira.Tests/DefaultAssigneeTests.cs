using System.Text.Json;
using System.Text.Json.Nodes;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Jira.Mapping;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>
/// The initial assignee (D11 in docs/jira-smoke.md): Jira logs no assignment made at creation, so without assignee changes the assignee of the
/// issue now is the one it has had since creation; with changes the first one says ("from"), and the field is not looked at. Only the account id is read.
/// </summary>
public class DefaultAssigneeTests
{
    private const string Fixture = "assignee-issues.unverified.json";

    private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StubJira Stub()
    {
        var answer = Fixtures.Object(Fixture);
        var issues = answer["issues"]!.AsArray();
        var logs = answer["issueChangeLogs"]!.AsArray();

        return new StubJira().WithProject("ASG").WithFields()
            .On("POST", "/rest/api/3/issue/bulkfetch", request =>
            {
                var asked = request.BodyJson["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();
                var found = issues.Where(issue => asked.Contains(issue!["id"]!.GetValue<string>())).Select(issue => issue!.DeepClone());
                return JiraDatasetServer.Json(200, new JsonObject { ["issues"] = new JsonArray([.. found]), ["issueErrors"] = new JsonArray() });
            })
            .On("POST", "/rest/api/3/changelog/bulkfetch", request =>
            {
                var asked = request.BodyJson["issueIdsOrKeys"]!.AsArray().Select(node => node!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                var kept = logs.Where(log => asked.Contains(log!["issueId"]!.GetValue<string>())).Select(log => log!.DeepClone());
                return JiraDatasetServer.Json(200, new JsonObject { ["issueChangeLogs"] = new JsonArray([.. kept]) });
            });
    }

    private static async Task<(IReadOnlyList<TrackerIssue> Issues, Harness Harness)> LoadAsync(StubJira stub, params string[] ids)
    {
        var harness = Harness.Create();
        var result = await harness.Adapter.GetIssuesWithHistoryAsync(Harness.Connection(stub.Url), "ASG", ids, Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return (result.Value, harness);
    }

    private static async Task<TrackerIssue> OneAsync(string id)
    {
        using var stub = Stub();
        var (issues, harness) = await LoadAsync(stub, id);
        harness.Dispose();
        return issues.Single();
    }

    [Fact]
    public async Task AssignedWhenCreated_NeverReassigned_TheCurrentAssigneeIsTheInitialOne()
    {
        var issue = await OneAsync("11001");

        issue.InitialAssigneeId.ShouldBe("acc-created");
        issue.Changes.ShouldNotContain(change => change.Field == TrackerFields.Assignee, "Jira logs no assignment made at creation");
    }

    [Fact]
    public async Task ReassignedOnce_TheFirstChangeSaysWhoItWas_AndTheFieldIsIgnored()
    {
        var issue = await OneAsync("11002");

        issue.InitialAssigneeId.ShouldBe("acc-first", "not the acc-now of the field");
        issue.Changes.Single(change => change.Field == TrackerFields.Assignee).ShouldSatisfyAllConditions(
            change => change.FromId.ShouldBe("acc-first"),
            change => change.ToId.ShouldBe("acc-now"));
    }

    [Fact]
    public async Task NeverAssigned_ThereIsNoInitialAssignee()
    {
        var issue = await OneAsync("11003");

        issue.InitialAssigneeId.ShouldBeNull();
        issue.Changes.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnAssigneeWithoutNameAndEmailAddress_IsRead_ByItsAccountId()
    {
        var issue = await OneAsync("11004");

        issue.InitialAssigneeId.ShouldBe("acc-bare");
    }

    [Theory]
    [InlineData("""{ "displayName": "Somebody", "emailAddress": "somebody@example.com" }""")]
    [InlineData("""{}""")]
    [InlineData("""{ "accountId": "" }""")]
    [InlineData("""{ "accountId": "   " }""")]
    [InlineData("""{ "accountId": null }""")]
    [InlineData("""{ "accountId": 42 }""")]
    [InlineData("""null""")]
    [InlineData("""[]""")]
    [InlineData("\"acc-1\"")]
    public void AnAssigneeWithoutAnAccountId_OrOfAnotherShape_MeansNobody(string assignee)
    {
        var raw = B.Issue(extra: JsonNode.Parse($$"""{ "assignee": {{assignee}} }"""));

        var issue = JiraIssueMapper.Map(raw, NormalizedChangelog.Empty, null, new HashSet<string>())!;

        issue.InitialAssigneeId.ShouldBeNull();
    }

    [Fact]
    public void NoAssigneeFieldAtAll_MeansNobody()
        => JiraIssueMapper.Map(B.Issue(), NormalizedChangelog.Empty, null, new HashSet<string>())!.InitialAssigneeId.ShouldBeNull();

    [Fact]
    public async Task OfTheAssignee_OnlyTheAccountId_ReachesTheModel_OrTheLog()
    {
        using var stub = Stub();
        var (issues, harness) = await LoadAsync(stub, "11006", "11005");
        using var _ = harness;

        issues.Single(issue => issue.Key == "ASG-6").InitialAssigneeId.ShouldBe("acc-named");
        var model = JsonSerializer.Serialize(issues, WebOptions);
        foreach (var text in new[] { "Olena", "Kovalenko", "@example.com", "avatar", "Somebody", "Europe/Kyiv", "somebody@" })
        {
            model.ShouldNotContain(text, Case.Insensitive);
            harness.Logs.Records.ShouldAllBe(record => !record.Contains(text, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task AnInitialAssignee_OfTypeAtlassian_WhoIsAnAppAuthorElsewhereInTheRequest_IsABot_AloneHeIsAPerson()
    {
        using var stub = Stub();
        var (together, harnessTogether) = await LoadAsync(stub, "11001", "11002");
        var (alone, harnessAlone) = await LoadAsync(stub, "11001");
        using var _ = harnessTogether;
        using var __ = harnessAlone;

        together.Single(issue => issue.Key == "ASG-1").BotAccountIds.ShouldBe(["acc-created"]);
        alone.Single().BotAccountIds.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheAssigneeIsAskedFor_AsAFieldOfTheIssue_AndNothingElseOfThePeople()
    {
        using var stub = Stub();
        var (_, harness) = await LoadAsync(stub, "11001");
        using var __ = harness;

        var fields = stub.Requests.Single(request => request.Path == "/rest/api/3/issue/bulkfetch").BodyJson["fields"]!.AsArray().Select(node => node!.GetValue<string>()).ToList();

        fields.ShouldContain("assignee");
        fields.ShouldNotContain("creator");
        fields.ShouldNotContain("reporter");
    }

    // ---- The account type of the assignee: only "app" makes a bot

    [Fact]
    public async Task AssignedToAnAppAccount_WhenCreated_WithoutEdits_TheAssigneeIsABot_EvenAlone()
    {
        var issue = await OneAsync("11007");

        issue.InitialAssigneeId.ShouldBe("acc-app");
        issue.BotAccountIds.ShouldBe(["acc-app"]);
        issue.Changes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("11008", "acc-person", "an atlassian account")]
    [InlineData("11009", "acc-notype", "no account type at all")]
    [InlineData("11010", "acc-strange", "a type nobody knows")]
    [InlineData("11011", "acc-desk", "a customer (service desk) account")]
    public async Task AssignedToAnyOtherKindOfAccount_TheAssigneeIsAPerson_NotABot(string id, string account, string kind)
    {
        var issue = await OneAsync(id);

        issue.InitialAssigneeId.ShouldBe(account, kind);
        issue.BotAccountIds.ShouldBeEmpty(kind);
    }

    [Fact]
    public async Task WhenTheHistoryHasAssigneeChanges_TheFieldIsIgnored_ItsTypeToo()
    {
        var issue = await OneAsync("11012");

        issue.InitialAssigneeId.ShouldBe("acc-human");
        issue.BotAccountIds.ShouldBeEmpty("the field says acc-app-now is an app, but the history is what counts, and it never shows that account as an author");
    }

    [Theory]
    [InlineData("\"app\"", true)]
    [InlineData("\"APP\"", true)]
    [InlineData("\" app \"", true)]
    [InlineData("\"atlassian\"", false)]
    [InlineData("\"customer\"", false)]
    [InlineData("\"unknown\"", false)]
    [InlineData("\"application\"", false)]
    [InlineData("\"\"", false)]
    [InlineData("null", false)]
    [InlineData("42", false)]
    [InlineData("true", false)]
    [InlineData("[\"app\"]", false)]
    public void OnlyTheTypeApp_MakesTheAssigneeABot(string accountType, bool bot)
    {
        var raw = B.Issue(extra: JsonNode.Parse($$"""{ "assignee": { "accountId": "acc-x", "accountType": {{accountType}} } }"""));

        var issue = JiraIssueMapper.Map(raw, NormalizedChangelog.Empty, null, new HashSet<string>())!;

        issue.BotAccountIds.ShouldBe(bot ? ["acc-x"] : []);
    }

    [Fact]
    public void AnAppType_WithoutAnAccountId_MakesNobodyABot()
    {
        var raw = B.Issue(extra: JsonNode.Parse("""{ "assignee": { "accountType": "app" } }"""));

        var issue = JiraIssueMapper.Map(raw, NormalizedChangelog.Empty, null, new HashSet<string>())!;

        issue.InitialAssigneeId.ShouldBeNull();
        issue.BotAccountIds.ShouldBeEmpty();
    }

    [Fact]
    public async Task OfTheAccountType_NothingButTheBotFlag_IsInTheModelOrTheLog()
    {
        using var stub = Stub();
        var (issues, harness) = await LoadAsync(stub, "11007", "11008", "11009", "11010", "11011", "11012");
        using var _ = harness;

        // What the model can carry of a person is an account id; of the type only "bot or not" remains, as a list of the bots' account ids.
        var names = typeof(TrackerIssue).GetProperties().Select(property => property.Name)
            .Concat(typeof(TrackerChange).GetProperties().Select(property => property.Name));
        names.ShouldNotContain(name => name.Contains("AccountType", StringComparison.OrdinalIgnoreCase));

        var model = JsonSerializer.Serialize(issues, WebOptions);
        foreach (var text in new[] { "accountType", "atlassian", "customer", "robot-from-the-future", "avatar", "displayName", "emailAddress" })
        {
            model.ShouldNotContain(text, Case.Insensitive);
            harness.Logs.Records.ShouldAllBe(record => !record.Contains(text, StringComparison.OrdinalIgnoreCase));
        }

        issues.SelectMany(issue => issue.BotAccountIds).ShouldBe(["acc-app"]);
        harness.Logs.Records.ShouldNotBeEmpty();
    }
}
