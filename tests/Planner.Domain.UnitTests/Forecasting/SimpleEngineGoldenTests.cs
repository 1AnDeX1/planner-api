using System.Text.Json;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;

namespace Planner.Domain.UnitTests.Forecasting;

/// <summary>
/// The engine against the reference implementation (<c>tests/fixtures/simple/simple_engine_ref.py</c>): every one of the 21 scenarios.
/// Integers and enums must match exactly, <c>double</c> values within 1e-9. The reference is read, never changed, and nothing is tuned to it.
/// </summary>
public class SimpleEngineGoldenTests
{
    private const double Tolerance = 1e-9;

    [Fact]
    public void Fixture_HasTheTwentyOneScenarios()
        => SimpleEngineCases.All.Count.ShouldBe(SimpleEngineCases.ExpectedCaseCount);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Run_Scenario_MatchesTheReference(string name)
    {
        var scenario = SimpleEngineCases.Get(name);
        var expected = scenario.Expected;

        var result = new SimpleForecastEngine(scenario.Settings).Run(scenario.Request, scenario.History, scenario.Parameters);

        Camel(result.Status).ShouldBe(expected.GetProperty("status").GetString());
        (result.AbstainReason is { } reason ? Camel(reason) : null).ShouldBe(Nullable(expected, "abstainReason"));
        result.P15Minutes.ShouldBe(NullableInt(expected, "p15Minutes"));
        result.P50Minutes.ShouldBe(NullableInt(expected, "p50Minutes"));
        result.P85Minutes.ShouldBe(NullableInt(expected, "p85Minutes"));
        (result.Confidence is { } confidence ? Camel(confidence) : null).ShouldBe(Nullable(expected, "confidence"));
        result.UsableIssueCount.ShouldBe(expected.GetProperty("usableIssueCount").GetInt32());
        result.Engine.ShouldBe(expected.GetProperty("engine").GetString());
        result.ModelVersion.ShouldBe(expected.GetProperty("modelVersion").GetString());
        result.NominalCoverage.ShouldBe(expected.GetProperty("nominalCoverage").GetDouble(), Tolerance);

        // What the primitive engine never fills.
        result.Z.ShouldBeNull();
        result.Breakdown.ShouldBeNull();
        result.Calibration.Applied.ShouldBeFalse();
        result.Calibration.QHat.ShouldBeNull();
        result.Calibration.SampleSize.ShouldBeNull();

        result.EffectiveAnalogCount.ShouldBe(expected.GetProperty("effectiveAnalogCount").GetDouble(), Tolerance);
        AssertMeanSimilarity(result, expected);
        AssertRisk(result, expected);
        AssertAnalogs(scenario, result, expected.GetProperty("analogs"));
        AssertNearest(scenario, result, expected.GetProperty("nearest"));
    }

    public static TheoryData<string> CaseNames() => SimpleEngineCases.CaseNames();

    private static void AssertMeanSimilarity(ForecastResult result, JsonElement expected)
    {
        if (expected.TryGetProperty("meanSimilarity", out var mean))
        {
            result.MeanSimilarity.ShouldNotBeNull();
            result.MeanSimilarity.Value.ShouldBe(mean.GetDouble(), Tolerance);
        }
        else
        {
            result.MeanSimilarity.ShouldBeNull();
        }
    }

    private static void AssertRisk(ForecastResult result, JsonElement expected)
    {
        var risk = expected.GetProperty("risk");
        if (risk.ValueKind == JsonValueKind.Null)
        {
            result.Risk.ShouldBeNull();
            return;
        }

        result.Risk.ShouldNotBeNull();
        result.Risk.ExceedProbability.ShouldBe(risk.GetProperty("exceedProbability").GetDouble(), Tolerance);
        Camel(result.Risk.Level).ShouldBe(risk.GetProperty("level").GetString());
    }

    private static void AssertAnalogs(SimpleEngineCase scenario, ForecastResult result, JsonElement expected)
    {
        var expectedAnalogs = expected.EnumerateArray().ToArray();
        result.Analogs.Select(a => scenario.KeyById[a.IssueId]).ToArray()
            .ShouldBe(expectedAnalogs.Select(a => a.GetProperty("key").GetString()!).ToArray(), "the analogs and their order");

        for (var i = 0; i < expectedAnalogs.Length; i++)
        {
            var want = expectedAnalogs[i];
            var got = result.Analogs[i];
            var label = $"analog {want.GetProperty("key").GetString()}";

            got.Rank.ShouldBe(want.GetProperty("rank").GetInt32(), label);
            got.Distance.ShouldBe(want.GetProperty("distance").GetDouble(), Tolerance, label);
            got.Similarity.ShouldBe(want.GetProperty("similarity").GetDouble(), Tolerance, label);
            got.Weight.ShouldBe(want.GetProperty("weight").GetDouble(), Tolerance, label);
            got.Excluded.ShouldBe(want.GetProperty("excluded").GetBoolean(), label);
            got.AddedManually.ShouldBe(want.GetProperty("addedManually").GetBoolean(), label);
            Camel(got.Hint).ShouldBe(want.GetProperty("hint").GetString(), label);
            got.ActiveMinutes.ShouldBe(want.GetProperty("activeMinutes").GetInt32(), label);

            got.WhySimilar.Select(w => (Camel(w.Code), w.Value)).ToArray()
                .ShouldBe(want.GetProperty("whySimilar").EnumerateArray().Select(w => (w.GetProperty("code").GetString()!, Nullable(w, "value"))).ToArray(), label);

            var contribution = want.GetProperty("contribution");
            AssertContribution(got.Contribution.Type, contribution, "type", label);
            AssertContribution(got.Contribution.Labels, contribution, "labels", label);
            AssertContribution(got.Contribution.Components, contribution, "components", label);
            AssertContribution(got.Contribution.Complexity, contribution, "complexity", label);
            AssertContribution(got.Contribution.Text, contribution, "text", label);
        }
    }

    private static void AssertContribution(double? actual, JsonElement contribution, string feature, string label)
    {
        var want = contribution.GetProperty(feature);
        if (want.ValueKind == JsonValueKind.Null)
        {
            actual.ShouldBeNull($"{label}, {feature}");
            return;
        }

        actual.ShouldNotBeNull($"{label}, {feature}");
        actual.Value.ShouldBe(want.GetDouble(), Tolerance, $"{label}, {feature}");
    }

    private static void AssertNearest(SimpleEngineCase scenario, ForecastResult result, JsonElement expected)
    {
        var expectedNearest = expected.EnumerateArray().ToArray();
        result.Nearest.Select(n => scenario.KeyById[n.IssueId]).ToArray()
            .ShouldBe(expectedNearest.Select(n => n.GetProperty("key").GetString()!).ToArray(), "the nearest issues and their order");

        for (var i = 0; i < expectedNearest.Length; i++)
        {
            result.Nearest[i].Rank.ShouldBe(expectedNearest[i].GetProperty("rank").GetInt32());
            result.Nearest[i].Distance.ShouldBe(expectedNearest[i].GetProperty("distance").GetDouble(), Tolerance);
            result.Nearest[i].Similarity.ShouldBe(expectedNearest[i].GetProperty("similarity").GetDouble(), Tolerance);
        }
    }

    private static string Camel(Enum value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static string? Nullable(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;

    private static int? NullableInt(JsonElement parent, string name)
        => parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetInt32() : null;
}
