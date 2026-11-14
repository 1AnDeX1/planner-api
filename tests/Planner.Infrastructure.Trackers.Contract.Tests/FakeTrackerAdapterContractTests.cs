using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Contract.Tests;

public class FakeTrackerAdapterContractTests : TrackerAdapterContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConnectionInfo On(string host) => new(TrackerType.Fake, $"https://{host}", null, new NoCredentials());

    protected override ITrackerAdapter CreateAdapter() => new FakeTrackerAdapter();

    protected override TrackerType ExpectedType => TrackerType.Fake;

    protected override ConnectionInfo ValidConnection => On("demo.fake.local");

    protected override string KnownProjectKey => "DEMO";

    protected override string KnownOpenIssueId
        => StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "DEMO")
            .Issues.First(issue => issue.CurrentStatusCategory != TrackerCategory.Done).ExternalId;

    protected override string KnownIssueKey => StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "DEMO").Issues[0].Key;

    protected override string KnownPersonQuery => "Olena";

    protected override string KnownPersonAccountId => "acc-1";

    protected override (string Query, string AccountId)? KnownBot => ("Automation", "bot-automation");

    protected override IReadOnlyList<(ConnectionInfo Connection, string ExpectedCode)> FailureScenarios =>
    [
        (On("rejected.fake.local"), TrackerErrors.CredentialsRejectedCode),
        (On("forbidden.fake.local"), TrackerErrors.PermissionDeniedCode),
        (On("down.fake.local"), TrackerErrors.UnavailableCode),
        (On("ratelimited.fake.local"), TrackerErrors.RateLimitedCode),
    ];

    // ---- Specific to the demo tracker

    [Fact]
    public async Task TestConnection_Success_ReportsTheFakeTenant()
    {
        var result = await new FakeTrackerAdapter().TestConnectionAsync(ValidConnection, Ct);

        result.Value.ShouldBe(new ConnectionCheck("fake-tenant", "Fake Tracker"));
    }

    [Fact]
    public async Task ListProjects_ReturnsTheTwoDemoProjects()
    {
        var result = await new FakeTrackerAdapter().ListProjectsAsync(ValidConnection, Ct);

        result.Value.ShouldBe(
        [
            new TrackerProject("10001", "DEMO", "Demo Shop"),
            new TrackerProject("10002", "SMALL", "Small Project"),
        ]);
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public async Task ListStatuses_ReturnsTheSixStatusesOfTheDemoWorkflow(string projectKey)
    {
        var result = await new FakeTrackerAdapter().ListStatusesAsync(ValidConnection, projectKey, Ct);

        result.Value.Select(status => (status.ExternalId, status.Name, status.Category, status.Position, status.InWorkflow)).ShouldBe(
        [
            ("1", "To Do", TrackerCategory.ToDo, (int?)1, true),
            ("2", "In Progress", TrackerCategory.InProgress, 2, true),
            ("3", "Code Review", TrackerCategory.InProgress, 3, true),
            ("4", "QA", TrackerCategory.InProgress, 4, true),
            ("5", "Blocked", TrackerCategory.InProgress, 5, true),
            ("6", "Done", TrackerCategory.Done, 6, true),
        ]);
    }

    [Fact]
    public void Capabilities_AreTheDocumentedOnes()
        => new FakeTrackerAdapter().Capabilities.ShouldBe(new TrackerCapabilities(true, true, false, false, 100));

    [Theory]
    [InlineData("rejected.fake.local", "tracker.credentials_rejected", ErrorType.Validation)]
    [InlineData("forbidden.fake.local", "tracker.permission_denied", ErrorType.Validation)]
    [InlineData("down.fake.local", "tracker.unavailable", ErrorType.ExternalService)]
    [InlineData("ratelimited.fake.local", "tracker.rate_limited", ErrorType.ExternalService)]
    public async Task ScenarioHosts_FailEveryCall(string host, string code, ErrorType type)
    {
        var adapter = new FakeTrackerAdapter();
        var connection = On(host);

        var results = new Result[]
        {
            await adapter.TestConnectionAsync(connection, Ct),
            await adapter.ListProjectsAsync(connection, Ct),
            await adapter.ListStatusesAsync(connection, "DEMO", Ct),
            await adapter.ListCompletedIssueIdsAsync(connection, "DEMO", null, null, Ct),
            await adapter.GetIssuesWithHistoryAsync(connection, "DEMO", ["10001"], Ct),
        };

        results.ShouldAllBe(result => result.IsFailure && result.Error!.Code == code && result.Error.Type == type);
    }

    [Fact]
    public async Task FlakyHost_SecondHistoryCallFails_FirstAndThirdSucceed()
    {
        var adapter = new FakeTrackerAdapter();
        var flaky = On("flaky.fake.local");
        var ids = new[] { KnownOpenIssueId };

        var first = await adapter.GetIssuesWithHistoryAsync(flaky, "DEMO", ids, Ct);
        var second = await adapter.GetIssuesWithHistoryAsync(flaky, "DEMO", ids, Ct);
        var third = await adapter.GetIssuesWithHistoryAsync(flaky, "DEMO", ids, Ct);

        first.IsSuccess.ShouldBeTrue(first.Error?.Code);
        second.IsFailure.ShouldBeTrue();
        second.Error!.Code.ShouldBe(TrackerErrors.UnavailableCode);
        second.Error.Type.ShouldBe(ErrorType.ExternalService);
        third.IsSuccess.ShouldBeTrue(third.Error?.Code);
    }

    [Theory]
    [InlineData("DEMO", 700)]
    [InlineData("SMALL", 15)]
    public async Task ListCompletedIssueIds_ReturnsEveryCompletedIssueOfTheProject(string projectKey, int expected)
    {
        var adapter = new FakeTrackerAdapter();
        var ids = new List<string>();
        string? token = null;

        do
        {
            var page = await adapter.ListCompletedIssueIdsAsync(ValidConnection, projectKey, null, token, Ct);
            ids.AddRange(page.Value.Ids);
            token = page.Value.NextPageToken;
        }
        while (token is not null);

        ids.Count.ShouldBe(expected);
        ids.ShouldBeUnique();
    }

    [Fact]
    public async Task GetIssuesWithHistory_BotAccount_IsListedAndNeverAnAssignee()
    {
        var adapter = new FakeTrackerAdapter();

        var result = await adapter.GetIssuesWithHistoryAsync(ValidConnection, "DEMO", Enumerable.Range(10001, 200).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray(), Ct);

        result.Value.Count.ShouldBe(200);
        result.Value.ShouldAllBe(issue => issue.BotAccountIds.Contains("bot-automation"));
        result.Value.SelectMany(issue => issue.Changes).Where(change => change.Field == "assignee")
            .ShouldAllBe(change => change.ToId != "bot-automation");
    }

    [Theory]
    [InlineData("REJECTED.fake.local")]
    [InlineData("rejected.fake.local:8443")]
    public async Task ScenarioHosts_IgnoreCaseAndPort(string host)
    {
        var result = await new FakeTrackerAdapter().TestConnectionAsync(On(host), Ct);

        result.Error!.Code.ShouldBe(TrackerErrors.CredentialsRejectedCode);
    }

    [Theory]
    [InlineData("acc-3", "acc-3")]
    [InlineData("MELNYK", "acc-3")]
    [InlineData("  Taras ", "acc-2")]
    public async Task FindPersons_MatchesTheNameOrTheAccountId_ByAnySubstring(string query, string expected)
    {
        var result = await new FakeTrackerAdapter().FindPersonsAsync(ValidConnection, query, Ct);

        result.Value.Select(hit => hit.ExternalAccountId).ShouldBe([expected]);
    }

    [Fact]
    public async Task FindPersons_AccQuery_ListsTheSixPeopleInTheRosterOrder()
    {
        var result = await new FakeTrackerAdapter().FindPersonsAsync(ValidConnection, "acc", Ct);

        result.Value.Select(hit => hit.ExternalAccountId).ShouldBe(["acc-1", "acc-2", "acc-3", "acc-4", "acc-5", "acc-6"]);
    }

    [Fact]
    public async Task GetIssueByKey_ProjectsDoNotMix_AKeyOfTheOtherProjectIsNotFound()
    {
        var smallKey = StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "SMALL").Issues[0].Key;

        var result = await new FakeTrackerAdapter().GetIssueByKeyAsync(ValidConnection, "DEMO", smallKey, Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBeNull();
    }

    [Fact]
    public async Task NewMethodsOfPlan10_ScenarioHosts_FailLikeEveryOtherCall()
    {
        var adapter = new FakeTrackerAdapter();

        var down = await adapter.GetIssueByKeyAsync(On("down.fake.local"), "DEMO", KnownIssueKey, Ct);
        var people = await adapter.FindPersonsAsync(On("ratelimited.fake.local"), "Olena", Ct);

        down.Error!.Code.ShouldBe(TrackerErrors.UnavailableCode);
        people.Error!.Code.ShouldBe(TrackerErrors.RateLimitedCode);
    }

    [Fact]
    public void BuildIssueUrl_AppendsBrowseAndTheKey()
        => new FakeTrackerAdapter().BuildIssueUrl(On("demo.fake.local"), "DEMO", "DEMO-7").ToString().ShouldBe("https://demo.fake.local/browse/DEMO-7");
}
