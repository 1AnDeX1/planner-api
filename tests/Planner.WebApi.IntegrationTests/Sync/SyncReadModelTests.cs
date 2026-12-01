using System.Net;
using System.Text.Json;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.WebApi.IntegrationTests.TestSupport;
using static Planner.WebApi.IntegrationTests.Sync.ImportedDemoFixture;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>The data quality report, the facets, the readiness, who may see what, and what the answers must not contain.</summary>
[Trait("UC", "UC-01")]
public class SyncReadModelTests : IClassFixture<ImportedDemoFixture>
{
    private const int LowDataBelow = 5;

    private readonly ImportedDemoFixture _fixture;

    public SyncReadModelTests(ImportedDemoFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IEnumerable<(TrackerIssue Issue, FakeIssueTruth Truth)> EligibleIssues(string key)
        => Truth.Eligible(key).Select(truth => (Truth.Issue(key, truth.Key), truth));

    // Sorted: two dictionaries are compared in order, and the order of the groups is not what these tests are about.
    private static SortedDictionary<string, int> Count(IEnumerable<string> values)
        => new(values.GroupBy(value => value, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal), StringComparer.Ordinal);

    private static SortedDictionary<string, int> CountsOf(JsonElement array, string valueProperty = "value")
        => new(array.EnumerateArray().ToDictionary(item => item.GetProperty(valueProperty).GetString()!, item => item.GetProperty("count").GetInt32(), StringComparer.Ordinal), StringComparer.Ordinal);

    // ---- 12. the data quality report ------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task DataQuality_OfDemo_AgreesWithTheTruthOfTheGenerator()
    {
        using var json = await _fixture.Demo.GetJsonAsync("/data-quality");
        var root = json.RootElement;
        var completed = Truth.Completed("DEMO");
        var eligible = Truth.Eligible("DEMO");

        root.GetProperty("completedCount").GetInt32().ShouldBe(completed.Count);
        root.GetProperty("eligibleCount").GetInt32().ShouldBe(eligible.Count);

        // The reasons, most frequent first.
        var reasons = root.GetProperty("ineligible").EnumerateArray().Select(item => (Reason: item.GetProperty("reason").GetString()!, Count: item.GetProperty("count").GetInt32())).ToArray();
        reasons.ShouldBe(
            [.. Truth.IneligibleCounts("DEMO").Select(pair => (Reason: CamelCase(pair.Key), Count: pair.Value)).OrderByDescending(pair => pair.Count).ThenBy(pair => pair.Reason, StringComparer.Ordinal)],
            ignoreOrder: false);
        reasons.Select(pair => pair.Count).ShouldBe([24, 20, 12, 4]);

        var qualities = completed.Select(truth => CamelCase(Truth.Issue("DEMO", truth.Key).SnapshotQuality));
        CountsOf(root.GetProperty("snapshotQuality"), "quality").ShouldBe(Count(qualities));

        var completions = eligible.Select(truth => ActiveTimeOracle.CompletedAt(Truth.Issue("DEMO", truth.Key))!.Value).ToArray();
        var range = root.GetProperty("completedRange");
        range.GetProperty("from").GetDateTimeOffset().ShouldBe(completions.Min());
        range.GetProperty("to").GetDateTimeOffset().ShouldBe(completions.Max());

        var withPoints = EligibleIssues("DEMO").Count(pair => pair.Issue.StoryPoints is not null);
        root.GetProperty("complexityCoverage").GetDouble().ShouldBe((double)withPoints / eligible.Count, 1e-9);

        // Where the target time of the completed issues comes from: counts, shares, and how many of each are usable.
        var sources = root.GetProperty("targetSources").EnumerateArray().ToDictionary(item => item.GetProperty("source").GetString()!);
        foreach (var (name, source) in new (string, TargetSource?)[] { ("worklog", TargetSource.Worklog), ("estimate", TargetSource.Estimate), ("none", null) })
        {
            var expectedCompleted = completed.Count(truth => truth.TargetSource == source);
            sources[name].GetProperty("completedCount").GetInt32().ShouldBe(expectedCompleted, name);
            sources[name].GetProperty("completedShare").GetDouble().ShouldBe((double)expectedCompleted / completed.Count, 1e-9, name);
            sources[name].GetProperty("eligibleCount").GetInt32().ShouldBe(eligible.Count(truth => truth.TargetSource == source), name);
        }

        // Where the story points of the usable issues come from.
        var origins = root.GetProperty("storyPointsOrigins").EnumerateArray().ToDictionary(item => item.GetProperty("origin").GetString()!, item => item.GetProperty("eligibleCount").GetInt32());
        origins.GetValueOrDefault("creation").ShouldBe(eligible.Count(truth => truth.StoryPointsOrigin == StoryPointsOrigin.Creation));
        origins.GetValueOrDefault("firstSet").ShouldBe(eligible.Count(truth => truth.StoryPointsOrigin == StoryPointsOrigin.FirstSet));

        // The generator gives every completed issue a completion date.
        root.GetProperty("noCompletedAt").GetProperty("count").GetInt32().ShouldBe(0);
        root.GetProperty("noCompletedAt").GetProperty("beforeCreatedCount").GetInt32().ShouldBe(0);
        root.TryGetProperty("unconfirmedStatuses", out _).ShouldBeFalse("there are no statuses to confirm any more");
        // By type and by component: sums, counts per value, and the flag for values with too few issues.
        var byType = root.GetProperty("eligibleByType");
        CountsOf(byType).ShouldBe(Count(EligibleIssues("DEMO").Select(pair => pair.Issue.Snapshot.IssueType.Trim().ToLowerInvariant())));
        byType.EnumerateArray().Sum(item => item.GetProperty("count").GetInt32()).ShouldBe(eligible.Count);

        var byComponent = root.GetProperty("eligibleByComponent");
        CountsOf(byComponent).ShouldBe(Count(EligibleIssues("DEMO").SelectMany(pair => pair.Issue.Snapshot.Components).Select(component => component.Trim().ToLowerInvariant())));
        foreach (var group in byType.EnumerateArray().Concat(byComponent.EnumerateArray()))
        {
            group.GetProperty("lowData").GetBoolean().ShouldBe(group.GetProperty("count").GetInt32() < LowDataBelow);
        }

        var readiness = root.GetProperty("readiness");
        readiness.GetProperty("level").GetString().ShouldBe("green");
        readiness.GetProperty("eligibleCount").GetInt32().ShouldBe(eligible.Count);
        readiness.GetProperty("nMin").GetInt32().ShouldBe(ForecastParameters.Default.NMin);
        readiness.GetProperty("targetSources").GetProperty("worklog").GetInt32().ShouldBe(eligible.Count(truth => truth.TargetSource == TargetSource.Worklog));
        readiness.GetProperty("targetSources").GetProperty("estimate").GetInt32().ShouldBe(eligible.Count(truth => truth.TargetSource == TargetSource.Estimate));

        var lastSync = root.GetProperty("lastSync");
        lastSync.GetProperty("kind").GetString().ShouldBe("full");
        lastSync.GetProperty("status").GetString().ShouldBe("succeeded");
        lastSync.GetProperty("finishedAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddHours(-1));

        root.GetProperty("staleIssueCount").GetInt32().ShouldBe(0);
    }

    [DockerFact]
    public async Task DataQuality_OfSmall_FlagsTheValuesThatAreTooRareToRelyOn_AndIsRed()
    {
        using var json = await _fixture.Small.GetJsonAsync("/data-quality");
        var root = json.RootElement;

        root.GetProperty("completedCount").GetInt32().ShouldBe(Truth.Completed("SMALL").Count);
        root.GetProperty("eligibleCount").GetInt32().ShouldBe(Truth.Eligible("SMALL").Count);
        root.GetProperty("readiness").GetProperty("level").GetString().ShouldBe("red");

        var components = root.GetProperty("eligibleByComponent").EnumerateArray().ToArray();
        components.Sum(item => item.GetProperty("count").GetInt32()).ShouldBe(Truth.Eligible("SMALL").Count);
        components.Count(item => item.GetProperty("lowData").GetBoolean()).ShouldBeGreaterThan(0);
        components.ShouldAllBe(item => item.GetProperty("lowData").GetBoolean() == (item.GetProperty("count").GetInt32() < LowDataBelow));

        root.GetProperty("ineligible").EnumerateArray().Sum(item => item.GetProperty("count").GetInt32())
            .ShouldBe(Truth.Completed("SMALL").Count - Truth.Eligible("SMALL").Count);
    }

    [DockerFact]
    public async Task Readiness_OfTheProjects_IsGreenForDemoAndRedForSmall()
    {
        using var demo = await _fixture.Demo.GetJsonAsync(string.Empty);
        demo.RootElement.GetProperty("readiness").GetProperty("level").GetString().ShouldBe("green");
        demo.RootElement.GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(Truth.Eligible("DEMO").Count);

        using var small = await _fixture.Small.GetJsonAsync(string.Empty);
        small.RootElement.GetProperty("readiness").GetProperty("level").GetString().ShouldBe("red");
        small.RootElement.GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(Truth.Eligible("SMALL").Count);
    }

    [DockerFact]
    public async Task Facets_CountOnlyEligibleIssues_BySnapshot()
    {
        using var json = await _fixture.Demo.GetJsonAsync("/facets");
        var root = json.RootElement;
        var eligible = EligibleIssues("DEMO").ToArray();

        CountsOf(root.GetProperty("issueTypes")).ShouldBe(Count(eligible.Select(pair => pair.Issue.Snapshot.IssueType.Trim().ToLowerInvariant())));
        CountsOf(root.GetProperty("components")).ShouldBe(Count(eligible.SelectMany(pair => pair.Issue.Snapshot.Components).Select(component => component.Trim().ToLowerInvariant())));

        // Labels: the most frequent first, at most 100.
        var expectedLabels = Count(eligible.SelectMany(pair => pair.Issue.Snapshot.Labels).Select(label => label.Trim().ToLowerInvariant()))
            .OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(100)
            .Select(pair => (pair.Key, pair.Value)).ToArray();
        root.GetProperty("labels").EnumerateArray().Select(item => (item.GetProperty("value").GetString()!, item.GetProperty("count").GetInt32())).ToArray()
            .ShouldBe(expectedLabels, ignoreOrder: false);
    }

    // ---- 13. who may see what -------------------------------------------------------------------------------------------------

    public static TheoryData<string, string> TeamLeadEndpoints => new()
    {
        { "POST", "/sync" },
        { "GET", "/sync-runs" },
        { "GET", "/data-quality" },
    };

    private static HttpMethod Method(string name) => new(name);

    private static object? Body(string method) => method == "POST" ? new { kind = "recompute" } : null;

    [DockerTheory]
    [MemberData(nameof(TeamLeadEndpoints))]
    public async Task ADeveloper_IsForbiddenToStartRunsAndToSeeTheirStateAndTheQualityReport(string method, string path)
    {
        var developer = await SyncWorld.AddMemberAsync(_fixture.Factory, _fixture.Small, ProjectRole.Developer);

        var response = await _fixture.Small.SendAsync(Method(method), path, Body(method), developer.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("project.team_lead_required");
    }

    [DockerFact]
    public async Task ADeveloper_MaySeeTheFacets()
    {
        var developer = await SyncWorld.AddMemberAsync(_fixture.Factory, _fixture.Small, ProjectRole.Developer);

        var response = await _fixture.Small.SendAsync(HttpMethod.Get, "/facets", null, developer.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("issueTypes").GetArrayLength().ShouldBeGreaterThan(0);
    }

    [DockerTheory]
    [InlineData("POST", "/sync")]
    [InlineData("GET", "/sync-runs")]
    [InlineData("GET", "/data-quality")]
    [InlineData("GET", "/facets")]
    public async Task AStranger_SeesNothing_NotEvenThatTheProjectExists(string method, string path)
    {
        var stranger = await _fixture.Small.Client.RegisterAsync();

        var response = await _fixture.Small.SendAsync(Method(method), path, Body(method), stranger.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("project.not_found");
    }

    [DockerTheory]
    [InlineData("POST", "/sync")]
    [InlineData("GET", "/sync-runs")]
    [InlineData("GET", "/data-quality")]
    [InlineData("GET", "/facets")]
    public async Task WithoutAToken_EverythingIsUnauthorized(string method, string path)
    {
        var response = await SyncWorld.SendAsync(_fixture.Small.Client, Method(method), $"/api/v1/projects/{_fixture.Small.ProjectId}{path}", token: null, body: Body(method));

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [DockerFact]
    public async Task ATeamLeadOfAnotherProject_IsAStrangerHere()
    {
        // The lead of DEMO is a stranger to SMALL, and the other way round.
        (await _fixture.Small.SendAsync(HttpMethod.Get, "/data-quality", null, _fixture.Demo.Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await _fixture.Demo.SendAsync(HttpMethod.Get, "/sync-runs", null, _fixture.Small.Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- 15. privacy ----------------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task NoAnswer_NamesAnAssigneeOrAPerson()
    {
        var bodies = new List<string>();
        foreach (var path in new[] { string.Empty, "/sync-runs", "/data-quality", "/facets" })
        {
            var response = await _fixture.Demo.SendAsync(HttpMethod.Get, path);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            bodies.Add(await response.Content.ReadAsStringAsync(Ct));
        }

        var list = await SyncWorld.SendAsync(_fixture.Demo.Client, HttpMethod.Get, "/api/v1/projects", _fixture.Demo.Token);
        bodies.Add(await list.Content.ReadAsStringAsync(Ct));

        var forbidden = new[] { "primaryPerson", "personId", "assignee", "accountId", "acc-1", "acc-2", "acc-3", "acc-4", "acc-5", "acc-6", FakeDatasetSpec.BotAccountId };
        foreach (var body in bodies)
        {
            foreach (var word in forbidden)
            {
                body.ShouldNotContain(word, Case.Insensitive);
            }
        }
    }

    [DockerFact]
    public void TheLogOfTheRun_ContainsNeitherTheTextsOfIssuesNorTheSecretsOfTheTracker()
    {
        var issues = Truth.Project("DEMO").Issues;
        var secrets = new List<(string Label, string Secret)>
        {
            ("tracker token", TrackerToken),
            ("tracker account email", "ann@example.com"),
        };
        secrets.AddRange(issues.Take(60).Select((issue, index) => ($"summary of issue #{index}", issue.Summary)));
        secrets.AddRange(issues.Take(60).Select((issue, index) => ($"description of issue #{index}", issue.DescriptionPlain)));
        secrets.AddRange(FakeDatasetSpec.AccountIds.Select(account => ($"account {account}", account)));

        _fixture.ImportLogs.Count.ShouldBeGreaterThan(0);
        _fixture.ImportLogs.Any(logged => logged.Template.Contains("Sync run", StringComparison.Ordinal)).ShouldBeTrue("the run says what it does, in numbers");
        _fixture.ImportLogs.ShouldNotContainSecrets([.. secrets]);
    }

    [DockerFact]
    public async Task TheStateOfARun_ContainsOnlyCodes()
    {
        using var json = await _fixture.Demo.GetJsonAsync("/sync-runs");

        var item = json.RootElement.GetProperty("items")[0];
        item.EnumerateObject().Select(property => property.Name).Order().ShouldBe(
            ["eligibleCount", "errorCode", "fetchedCount", "finishedAt", "id", "ineligibleCount", "kind", "requestedBy", "startedAt", "status", "upsertedCount"]);
        item.GetProperty("requestedBy").GetString().ShouldBe("user");
        item.GetProperty("finishedAt").GetString().ShouldEndWith("Z", Case.Sensitive);
    }
}
