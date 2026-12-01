using System.Text.Json;
using System.Text.Json.Nodes;
using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Jira.Text;
using Planner.JiraSeed;

namespace Planner.Infrastructure.Trackers.Jira.Tests.Seed;

public class SeedPlanAndRequestTests
{
    private static readonly SeedPlan Plan = SeedPlan.Build(SeedPlan.DefaultCount);

    [Fact]
    public void Build_SameCount_GivesTheSameIssuesInTheSameOrder()
    {
        var again = SeedPlan.Build(FakeDataset.Generate(), SeedPlan.DefaultCount);

        again.Issues.Select(i => i.SourceKey).ShouldBe(Plan.Issues.Select(i => i.SourceKey));
        Plan.Count.ShouldBe(120);
        Plan.Issues.Select(i => i.SourceKey).Distinct().Count().ShouldBe(120);
    }

    [Fact]
    public void Build_TakesOnlyCompletedIssuesThatJiraCanReproduce()
    {
        var truth = StandardFakeDataSource.Dataset.Truth[SeedPlan.SourceProject];

        Plan.Issues.ShouldAllBe(i => truth.ByKey(i.SourceKey).Category != FakeIssueCategory.Open
                                     && truth.ByKey(i.SourceKey).Category != FakeIssueCategory.SnapshotInconsistent);
        Plan.Candidates.ShouldBe(696);
        Plan.LeftOutInconsistent.ShouldBe(4);
    }

    [Fact]
    public void Build_TimeOfAnIssueEqualsTheTruthOfTheGenerator()
    {
        var truth = StandardFakeDataSource.Dataset.Truth[SeedPlan.SourceProject];

        foreach (var issue in Plan.Issues)
        {
            var target = TargetTimeResolver.Resolve(issue.TimeSpentMinutes, issue.OriginalEstimateMinutes);
            (target?.Minutes).ShouldBe(truth.ByKey(issue.SourceKey).TargetMinutes);
            (target?.Source).ShouldBe(issue.TargetSource);
        }
    }

    [Fact]
    public void Build_HasEnoughEligibleIssuesOfEveryType()
        => Plan.Issues.Where(i => i.Category == FakeIssueCategory.Eligible)
            .GroupBy(i => i.IssueType)
            .Select(g => g.Count())
            .ShouldAllBe(count => count >= 10);

    [Theory]
    [InlineData(0)]
    [InlineData(697)]
    public void Build_CountOutOfRange_IsRefused(int count)
        => Should.Throw<SeedException>(() => SeedPlan.Build(count));

    [Fact]
    public void InCompletionOrder_IsOrderedByTheCompletionOfTheDemoTracker()
        => Plan.InCompletionOrder.Select(i => i.CompletedAt).ShouldBe(Plan.Issues.Select(i => i.CompletedAt).Order());

    [Fact]
    public void IssueBody_HasTheProjectTheMarkAndTheEstimateInMinutes()
    {
        var issue = Plan.Issues.First(i => i.OriginalEstimateMinutes is not null);

        var body = JiraRequests.Issue("PT2", issue, "10001", ["200"]);

        ((string?)body["fields"]!["project"]!["key"]).ShouldBe("PT2");
        ((string?)body["fields"]!["issuetype"]!["id"]).ShouldBe("10001");
        ((string?)body["fields"]!["summary"]).ShouldBe(issue.Summary);
        ((string?)body["fields"]!["components"]![0]!["id"]).ShouldBe("200");
        body["fields"]!["labels"]!.AsArray().Select(l => (string?)l).ShouldBe(issue.Labels);
        ((string?)body["fields"]!["timetracking"]!["originalEstimate"]).ShouldBe($"{issue.OriginalEstimateMinutes}m");
        ((string?)body["properties"]![0]!["key"]).ShouldBe("planner.seed");
        ((string?)body["properties"]![0]!["value"]!["source"]).ShouldBe(issue.SourceKey);
        body["fields"]!.AsObject().ContainsKey("assignee").ShouldBeFalse();
    }

    [Fact]
    public void IssueBody_WithoutAnEstimate_SendsNoTimeTracking()
    {
        var issue = Plan.Issues.First(i => i.OriginalEstimateMinutes is null);

        JiraRequests.Issue("PT2", issue, "1", [])["fields"]!.AsObject().ContainsKey("timetracking").ShouldBeFalse();
    }

    [Fact]
    public void Description_ReadByTheAdapter_IsTheDescriptionOfTheDemoTracker()
    {
        foreach (var issue in Plan.Issues)
        {
            using var document = JsonDocument.Parse(JiraRequests.Adf(issue.Description)!.ToJsonString());

            AdfToPlainText.Convert(document.RootElement).ShouldBe(issue.Description);
        }
    }

    [Fact]
    public void Description_Blank_IsLeftOut() => JiraRequests.Adf("  ").ShouldBeNull();

    [Fact]
    public void WorklogBody_IsInSecondsAndStartedBeforeTheCompletion()
    {
        var issue = Plan.Issues.First(i => i.TimeSpentMinutes is not null);

        var body = JiraRequests.Worklog(issue);

        ((int)body["timeSpentSeconds"]!).ShouldBe(issue.TimeSpentMinutes!.Value * 60);
        var started = (string)body["started"]!;
        started.ShouldEndWith("+0000");
        DateTimeOffset.Parse(started, System.Globalization.CultureInfo.InvariantCulture).ShouldBeLessThan(issue.CompletedAt);
    }

    [Fact]
    public void TransitionBody_SetsAResolutionOnlyWhenGiven()
    {
        JiraRequests.Transition("31", null).ContainsKey("fields").ShouldBeFalse();
        ((string?)JiraRequests.Transition("31", "Duplicate")["fields"]!["resolution"]!["name"]).ShouldBe("Duplicate");
    }

    [Fact]
    public void Csv_HasARowPerIssueWithRepeatedColumnsAndUtcDates()
    {
        var lines = CsvExport.Write(Plan, null, false).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        lines.Length.ShouldBe(121);
        var header = lines[0].Split(',');
        header.Count(h => h == "Component").ShouldBe(1);
        header.Count(h => h == "Labels").ShouldBe(Plan.Issues.Max(i => i.Labels.Count));
        header.ShouldContain("Created");
        header.ShouldContain("Resolved");
        lines[1].ShouldContain(Plan.Issues[0].CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null, false, "{1}")]
    [InlineData(null, true, "{2}")]
    [InlineData("abc:123", false, "\"Planner seed;{0};abc:123;{1}\"")]
    public void Csv_WorklogCell(string? author, bool minutes, string pattern)
    {
        var row = Plan.Issues.ToList().FindIndex(i => i.TimeSpentMinutes is not null);
        var issue = Plan.Issues[row];
        var expected = string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            pattern,
            issue.WorkStartedAt!.Value.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            issue.TimeSpentMinutes * 60,
            issue.TimeSpentMinutes);

        // The first line is the header.
        CsvExport.Write(Plan, author, minutes).Split("\r\n")[row + 1].ShouldEndWith("," + expected);
    }

    [Fact]
    public void Csv_AnEmailAsTheAuthor_IsRefused()
        => Should.Throw<SeedException>(() => CsvExport.Write(Plan, "someone@example.test", false));

    [Theory]
    [InlineData("http://site.atlassian.net")]
    [InlineData("https://site.atlassian.net.evil.example")]
    [InlineData("https://atlassian.net")]
    [InlineData("https://.atlassian.net")]
    [InlineData("https://site.atlassian.net/jira")]
    [InlineData("https://site.atlassian.net:8443")]
    [InlineData("https://user@site.atlassian.net")]
    [InlineData("https://localhost")]
    public void Settings_AnyOtherAddress_IsRefusedWithoutRepeatingIt(string address)
    {
        var variables = StubJira.Variables();
        variables["JIRA_BASE_URL"] = address;

        var error = Should.Throw<SeedException>(() => SeedSettings.Read(name => variables.GetValueOrDefault(name)));

        error.Message.ShouldNotContain(address);
    }

    [Theory]
    [InlineData("pt2")]
    [InlineData("PT2\" OR project = X")]
    [InlineData("P")]
    public void Settings_ABadProjectKey_IsRefused(string key)
    {
        var variables = StubJira.Variables();
        variables["JIRA_PROJECT"] = key;

        Should.Throw<SeedException>(() => SeedSettings.Read(name => variables.GetValueOrDefault(name)));
    }

    [Fact]
    public void Settings_HideAndRemoveTheCredentials()
    {
        var variables = StubJira.Variables();
        var settings = SeedSettings.Read(name => variables.GetValueOrDefault(name));

        settings.ToString().ShouldNotContain(StubJira.Token);
        settings.ToString().ShouldNotContain(StubJira.Email);
        var cleaned = settings.Redact($"{StubJira.Email} {StubJira.Token} {settings.AuthorizationParameter} other@example.test");
        cleaned.ShouldBe("*** *** *** ***");
    }

    [Theory]
    [InlineData("/rest/api/3/issue", """{"fields":{"project":{"key":"OTHER"}}}""")]
    [InlineData("/rest/api/3/component", """{"project":"OTHER","name":"x"}""")]
    [InlineData("/rest/api/3/issue/PT2-1/worklog", "{}")]
    [InlineData("/rest/api/3/issue/PT2-1/transitions", "{}")]
    [InlineData("/rest/api/3/issue/PT2-2/comment", "{}")]
    [InlineData("/rest/api/3/issue/bulk", """{"fields":{"project":{"key":"PT2"}}}""")]
    [InlineData("/rest/api/3/project", "{}")]
    public void Guard_RefusesEveryOtherWrite(string path, string body)
    {
        var guard = new WriteGuard("PT2", allowWrites: true);
        guard.Own("PT2-2");

        Should.Throw<SeedException>(() => guard.Check(HttpMethod.Post, path, JsonNode.Parse(body)!.AsObject()));
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public void Guard_RefusesEveryOtherMethod(string method)
    {
        var guard = new WriteGuard("PT2", allowWrites: true);
        guard.Own("PT2-2");

        Should.Throw<SeedException>(() => guard.Check(new HttpMethod(method), "/rest/api/3/issue/PT2-2/worklog", []));
    }

    [Fact]
    public void Guard_ReadOnly_RefusesEvenAnAllowedPath()
    {
        var guard = new WriteGuard("PT2", allowWrites: false);

        Should.Throw<SeedException>(() => guard.Check(HttpMethod.Post, "/rest/api/3/component", JiraRequests.Component("PT2", "x")));
    }

    [Fact]
    public void Guard_AnIssueOfAnotherProject_CanNotBecomeOwn()
        => Should.Throw<SeedException>(() => new WriteGuard("PT2", allowWrites: true).Own("PT20-1"));
}
