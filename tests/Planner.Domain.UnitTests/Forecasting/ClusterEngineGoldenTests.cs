using System.Text.Json;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting;

/// <summary>
/// The engine against the independent reference implementation <c>tests/fixtures/cluster/cluster_ref.py</c> (same method, same random
/// generator, no shared code): integers exactly, doubles within 1e-9. The scenarios are in <c>cluster_cases.json</c>, which this test never edits.
/// </summary>
[Trait("UC", "UC-02")]
public class ClusterEngineGoldenTests
{
    private const double Tolerance = 1e-9;

    private static readonly Lazy<JsonElement[]> Cases = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "cluster_cases.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return [.. document.RootElement.EnumerateArray().Select(element => element.Clone())];
    });

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in Cases.Value)
        {
            data.Add(scenario.GetProperty("name").GetString()!);
        }

        return data;
    }

    [Fact]
    public void TheFixtureHasTheScenarios()
        => Cases.Value.Length.ShouldBeGreaterThanOrEqualTo(10);

    [Trait("Req", "FR-16")]
    [Theory]
    [MemberData(nameof(Names))]
    public void Engine_MatchesTheReference(string name)
    {
        var scenario = Cases.Value.Single(c => c.GetProperty("name").GetString() == name);
        var expected = scenario.GetProperty("expected");

        var parameters = ReadParameters(scenario.GetProperty("parameters"));
        var mode = scenario.GetProperty("mode").GetString() == "claude" ? TextMode.Claude : TextMode.Words;
        var asOf = DateTimeOffset.Parse(scenario.GetProperty("asOf").GetString()!, System.Globalization.CultureInfo.InvariantCulture);

        var issues = scenario.GetProperty("history").EnumerateArray().Select(ReadIssue(asOf)).ToList();
        var idsByKey = issues.ToDictionary(issue => issue.Key, issue => issue.Id);
        var keysById = issues.ToDictionary(issue => issue.Id, issue => issue.Key);

        var requestJson = scenario.GetProperty("request");
        var request = new ForecastRequest(
            requestJson.GetProperty("type").GetString()!,
            Set(Strings(requestJson.GetProperty("components"))),
            Set(Strings(requestJson.GetProperty("labels"))),
            Strings(requestJson.GetProperty("tokens")),
            Nullable(requestJson.GetProperty("concepts")),
            requestJson.GetProperty("estimate").ValueKind == JsonValueKind.Null ? null : requestJson.GetProperty("estimate").GetInt32(),
            asOf,
            Strings(requestJson.GetProperty("excluded")).Select(key => idsByKey[key]).ToHashSet(),
            Strings(requestJson.GetProperty("forced")).Select(key => idsByKey[key]).ToHashSet());

        var model = ClusterModelBuilder.Build(Snapshot(issues), parameters, asOf, mode, cancellationToken: TestContext.Current.CancellationToken);
        var result = new ClusterForecastEngine().Run(request, model, parameters);

        // The number of clusters of every type.
        foreach (var type in expected.GetProperty("ks").EnumerateObject())
        {
            model.Types[type.Name].K.ShouldBe(type.Value.GetInt32(), $"K of '{type.Name}'");
        }

        result.TextModeUsed.ShouldBe(expected.GetProperty("textMode").GetString() == "claude" ? TextMode.Claude : TextMode.Words);
        (result.TextFallback is null ? null : Camel(result.TextFallback.Value)).ShouldBe(expected.GetProperty("fallback").GetString());
        result.AnalogCount.ShouldBe(expected.GetProperty("analogCount").GetInt32());

        if (expected.GetProperty("status").GetString() == "abstained")
        {
            result.Status.ShouldBe(ForecastStatus.Abstained);
            Camel(result.AbstainReason!.Value).ShouldBe(expected.GetProperty("abstain").GetString());

            var nearest = expected.GetProperty("nearest").EnumerateArray().ToArray();
            result.Nearest.Count.ShouldBe(nearest.Length);
            for (var i = 0; i < nearest.Length; i++)
            {
                keysById[result.Nearest[i].IssueId].ShouldBe(nearest[i].GetProperty("key").GetString());
                result.Nearest[i].Rank.ShouldBe(nearest[i].GetProperty("rank").GetInt32());
                result.Nearest[i].Similarity.ShouldBe(nearest[i].GetProperty("similarity").GetDouble(), Tolerance);
            }

            return;
        }

        result.Status.ShouldBe(ForecastStatus.Ok);
        result.P15Minutes.ShouldBe(expected.GetProperty("p15").GetInt32());
        result.P50Minutes.ShouldBe(expected.GetProperty("p50").GetInt32());
        result.P85Minutes.ShouldBe(expected.GetProperty("p85").GetInt32());
        Camel(result.Confidence!.Value).ShouldBe(expected.GetProperty("confidence").GetString());

        var risk = expected.GetProperty("risk");
        if (risk.ValueKind == JsonValueKind.Null)
        {
            result.Risk.ShouldBeNull();
        }
        else
        {
            result.Risk!.ExceedProbability.ShouldBe(risk.GetProperty("probability").GetDouble(), Tolerance);
            Camel(result.Risk.Level).ShouldBe(risk.GetProperty("level").GetString());
        }

        var cluster = expected.GetProperty("cluster");
        result.Cluster!.Size.ShouldBe(cluster.GetProperty("size").GetInt32());
        result.Cluster.Merged.ShouldBe(cluster.GetProperty("merged").GetBoolean());
        result.Cluster.Similarity.ShouldBe(cluster.GetProperty("similarity").GetDouble(), Tolerance);

        var analogs = expected.GetProperty("analogs").EnumerateArray().ToArray();
        result.Analogs.Count.ShouldBe(analogs.Length);
        for (var i = 0; i < analogs.Length; i++)
        {
            var actual = result.Analogs[i];
            keysById[actual.IssueId].ShouldBe(analogs[i].GetProperty("key").GetString(), $"analog {i + 1}");
            actual.Rank.ShouldBe(analogs[i].GetProperty("rank").GetInt32());
            actual.Similarity.ShouldBe(analogs[i].GetProperty("similarity").GetDouble(), Tolerance);
            actual.WhySimilar.Text.ShouldBe(analogs[i].GetProperty("text").GetDouble(), Tolerance);
            actual.WhySimilar.Labels.ShouldBe(analogs[i].GetProperty("labels").GetDouble(), Tolerance);
            actual.WhySimilar.Area.ShouldBe(analogs[i].GetProperty("area").GetDouble(), Tolerance);
            actual.Excluded.ShouldBe(analogs[i].GetProperty("excluded").GetBoolean());
            actual.AddedManually.ShouldBe(analogs[i].GetProperty("addedManually").GetBoolean());
        }
    }

    private static string Camel(Enum value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    private static string[]? Nullable(JsonElement element) => element.ValueKind == JsonValueKind.Null ? null : Strings(element);

    private static Func<JsonElement, HistoricalIssue> ReadIssue(DateTimeOffset asOf)
        => json => new HistoricalIssue(
            Guid.NewGuid(),
            json.GetProperty("key").GetString()!,
            json.GetProperty("type").GetString(),
            Set(Strings(json.GetProperty("labels"))),
            Set(Strings(json.GetProperty("components"))),
            Strings(json.GetProperty("tokens")),
            Nullable(json.GetProperty("concepts")),
            asOf.AddDays(-json.GetProperty("ago").GetInt32()),
            json.GetProperty("minutes").GetInt32(),
            json.GetProperty("estimate").ValueKind == JsonValueKind.Null ? null : json.GetProperty("estimate").GetInt32());

    private static ForecastParameters ReadParameters(JsonElement json)
        => ForecastParameters.Default with
        {
            AlphaText = json.GetProperty("alphaText").GetDouble(),
            AlphaLabels = json.GetProperty("alphaLabels").GetDouble(),
            AlphaArea = json.GetProperty("alphaArea").GetDouble(),
            NMin = json.GetProperty("nMin").GetInt32(),
            SMin = json.GetProperty("sMin").GetDouble(),
            WMax = json.GetProperty("wMax").GetInt32(),
            EpsBorder = json.GetProperty("epsBorder").GetDouble(),
            NCl = json.GetProperty("nCl").GetInt32(),
            AnalogsShown = json.GetProperty("analogsShown").GetInt32(),
            RiskMediumFrom = json.GetProperty("riskMediumFrom").GetDouble(),
            RiskHighFrom = json.GetProperty("riskHighFrom").GetDouble(),
            TrustHighN = json.GetProperty("trustHighN").GetInt32(),
            TrustHighRatio = json.GetProperty("trustHighRatio").GetDouble(),
            TrustMediumN = json.GetProperty("trustMediumN").GetInt32(),
            TrustMediumRatio = json.GetProperty("trustMediumRatio").GetDouble(),
            Seed = json.GetProperty("seed").GetInt64(),
        };
}
