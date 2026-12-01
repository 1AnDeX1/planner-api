using System.Net;
using System.Text.Json;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary><c>GET /projects/{id}/forecast-input-options</c> on the imported DEMO and SMALL, with who may call it.</summary>
[Trait("UC", "UC-02")]
public class ForecastInputOptionsApiTests : IClassFixture<ImportedDemoFixture>
{
    private const string Path = "/forecast-input-options";
    private const int NMin = 5;

    private readonly ImportedDemoFixture _fixture;

    public ForecastInputOptionsApiTests(ImportedDemoFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Norm(string value) => value.Trim().ToLowerInvariant();

    private static (string Name, int Count)[] Counted(IEnumerable<string> values, int take = int.MaxValue)
        => [.. values.GroupBy(value => value, StringComparer.Ordinal)
            .Select(group => (Name: group.Key, Count: group.Count()))
            .OrderByDescending(pair => pair.Count).ThenBy(pair => pair.Name, StringComparer.Ordinal)
            .Take(take)];

    private static (string Name, int Count)[] ReadValues(JsonElement array)
        => [.. array.EnumerateArray().Select(item => (item.GetProperty("name").GetString()!, item.GetProperty("count").GetInt32()))];

    private async Task AssertAgainstTheTruthAsync(SyncWorld world, string key)
    {
        using var json = await world.GetJsonAsync(Path);
        var root = json.RootElement;
        var eligible = Truth.Eligible(key).Select(truth => Truth.Issue(key, truth.Key)).ToArray();

        // The types: all of them, with the count, forecastable from nMin, ordered like the other lists.
        var expectedTypes = Counted(eligible.Select(issue => Norm(issue.Snapshot.IssueType)));
        root.GetProperty("types").EnumerateArray()
            .Select(item => (item.GetProperty("name").GetString()!, item.GetProperty("eligibleCount").GetInt32(), item.GetProperty("forecastable").GetBoolean()))
            .ToArray()
            .ShouldBe([.. expectedTypes.Select(pair => (pair.Name, pair.Count, pair.Count >= NMin))], ignoreOrder: false);

        ReadValues(root.GetProperty("components")).ShouldBe(Counted(eligible.SelectMany(issue => issue.Snapshot.Components).Select(Norm), 100), ignoreOrder: false);
        ReadValues(root.GetProperty("labels")).ShouldBe(Counted(eligible.SelectMany(issue => issue.Snapshot.Labels).Select(Norm), 100), ignoreOrder: false);
    }

    [DockerFact]
    public async Task Demo_TheOptionsAreTheCountsOfTheEligibleIssues_InTheDocumentedOrder()
        => await AssertAgainstTheTruthAsync(_fixture.Demo, "DEMO");

    [DockerFact]
    public async Task Small_TheOptionsAreTheCountsOfTheEligibleIssues_AndASmallTypeIsNotForecastable()
    {
        await AssertAgainstTheTruthAsync(_fixture.Small, "SMALL");

        using var json = await _fixture.Small.GetJsonAsync(Path);
        json.RootElement.GetProperty("types").EnumerateArray()
            .Any(item => !item.GetProperty("forecastable").GetBoolean()).ShouldBeTrue("SMALL has 12 usable issues in three types: at least one has fewer than nMin");
    }

    [DockerFact]
    public async Task TheBoundIsTheProjectsNMin_NotAConstant()
    {
        var before = await ForecastableTypesAsync();
        before.ShouldNotBeEmpty();

        var patch = await _fixture.Small.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nMin = 500 });
        try
        {
            patch.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await ForecastableTypesAsync()).ShouldBeEmpty("nMin of 500 leaves no type with enough issues");
        }
        finally
        {
            (await _fixture.Small.SendAsync(HttpMethod.Patch, "/forecast-parameters", new { nMin = NMin })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await ForecastableTypesAsync()).ShouldBe(before);

        async Task<string[]> ForecastableTypesAsync()
        {
            using var json = await _fixture.Small.GetJsonAsync(Path);
            return [.. json.RootElement.GetProperty("types").EnumerateArray().Where(item => item.GetProperty("forecastable").GetBoolean()).Select(item => item.GetProperty("name").GetString()!)];
        }
    }

    // ---- who may call it ----------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task ADeveloper_MaySeeTheOptions()
    {
        var developer = await SyncWorld.AddMemberAsync(_fixture.Factory, _fixture.Small, ProjectRole.Developer);

        var response = await _fixture.Small.SendAsync(HttpMethod.Get, Path, null, developer.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("types").GetArrayLength().ShouldBeGreaterThan(0);
    }

    [DockerFact]
    public async Task AStranger_GetsNotFound_AndWithoutATokenUnauthorized()
    {
        var stranger = await _fixture.Small.Client.RegisterAsync();

        var response = await _fixture.Small.SendAsync(HttpMethod.Get, Path, null, stranger.AccessToken);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("project.not_found");

        (await SyncWorld.SendAsync(_fixture.Small.Client, HttpMethod.Get, $"/api/v1/projects/{_fixture.Small.ProjectId}{Path}", token: null, body: null))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await _fixture.Small.SendAsync(HttpMethod.Get, Path, null, _fixture.Demo.Token)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [DockerFact]
    public async Task TheAnswer_NamesNoPersonAndNoIssue()
    {
        var response = await _fixture.Demo.SendAsync(HttpMethod.Get, Path);
        var body = await response.Content.ReadAsStringAsync(Ct);

        foreach (var word in new[] { "primaryPerson", "personId", "assignee", "accountId", "\"key\"", "DEMO-" })
        {
            body.ShouldNotContain(word, Case.Insensitive);
        }
    }
}
