using System.Text.Json;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

/// <summary>The table of bounds that both <see cref="ForecastParameters.Validate"/> and the API read: it must say what the type has.</summary>
public class ForecastParameterRulesTests
{
    private static ForecastParameters Default => ForecastParameters.Default;

    /// <summary>The keys of <see cref="ForecastParameters"/> as the canonical JSON writes them, with <c>omega</c> flattened to <c>omega.*</c>.</summary>
    private static List<string> FlatKeysOfTheType()
    {
        using var document = JsonDocument.Parse(Default.CanonicalJson());
        var keys = new List<string>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                keys.AddRange(property.Value.EnumerateObject().Select(child => $"{property.Name}.{child.Name}"));
            }
            else
            {
                keys.Add(property.Name);
            }
        }

        return keys;
    }

    [Fact]
    public void Rules_CoverEveryParameterOfTheType_InTheOrderOfTheType()
        => ForecastParameterRules.All.Select(rule => rule.Key).ShouldBe(FlatKeysOfTheType());

    [Fact]
    public void Rules_HaveUniqueKeys()
        => ForecastParameterRules.All.Select(rule => rule.Key).Distinct().Count().ShouldBe(ForecastParameterRules.All.Count);

    [Fact]
    public void Rules_ReadTheValuesTheCanonicalJsonHas()
    {
        var changed = Default with { K = 7, TauDays = null, Omega = new Omega(2, 3, 4, 5, 6), Ridge = 1e-6 };
        using var document = JsonDocument.Parse(changed.CanonicalJson());

        foreach (var rule in ForecastParameterRules.All)
        {
            var parts = rule.Key.Split('.');
            var element = parts.Aggregate(document.RootElement, (current, part) => current.GetProperty(part));

            var expected = element.ValueKind == JsonValueKind.Null ? (double?)null : element.GetDouble();
            rule.Get(changed).ShouldBe(expected, rule.Key);
        }
    }

    [Fact]
    public void Defaults_AreInsideEveryBound()
    {
        foreach (var rule in ForecastParameterRules.All)
        {
            var value = rule.Get(Default);
            value.ShouldNotBeNull(rule.Key);
            rule.IsOutOfRange(value.Value).ShouldBeFalse($"{rule.Key}: the default must be a valid value");
        }
    }

    [Fact]
    public void OnlyTauDaysMayBeNull()
        => ForecastParameterRules.All.Where(rule => rule.Nullable).Select(rule => rule.Key).ShouldBe(["tauDays"]);

    [Fact]
    public void EveryBound_IsAnIntervalAndItsRelationsPointAtKeysOfTheTable()
    {
        foreach (var rule in ForecastParameterRules.All)
        {
            rule.Min.ShouldBeLessThan(rule.Max, rule.Key);

            foreach (var other in new[] { rule.MustBeLessThan, rule.MustNotExceed }.OfType<string>())
            {
                ForecastParameterRules.ByKey.ContainsKey(other).ShouldBeTrue($"{rule.Key} refers to {other}");
            }
        }
    }

    [Theory]
    [InlineData("omega.type", true, false)]
    [InlineData("kernelMinBandwidth", true, false)]
    [InlineData("trustHighFrom", true, true)]
    [InlineData("rhoDefault", false, true)]
    [InlineData("omega.labels", false, false)]
    public void ExclusiveBounds_AreThoseOfTheDocumentedIntervals(string key, bool minExclusive, bool maxExclusive)
    {
        var rule = ForecastParameterRules.ByKey[key];

        rule.MinExclusive.ShouldBe(minExclusive);
        rule.MaxExclusive.ShouldBe(maxExclusive);
    }

    [Fact]
    public void Relations_AreTheThreeCrossFieldRulesOfValidation()
    {
        ForecastParameterRules.All.Where(rule => rule.MustBeLessThan is not null).Select(rule => (rule.Key, rule.MustBeLessThan))
            .ShouldBe([("trustMediumFrom", "trustHighFrom"), ("riskMediumFrom", "riskHighFrom")]);
        ForecastParameterRules.All.Where(rule => rule.MustNotExceed is not null).Select(rule => (rule.Key, rule.MustNotExceed))
            .ShouldBe([("calibrationMin", "calibrationWindow")]);
    }

    [Fact]
    public void IsOutOfRange_NaNIsOutsideBothSides()
    {
        var rule = ForecastParameterRules.ByKey["kappa"];

        rule.IsBelowMin(double.NaN).ShouldBeTrue();
        rule.IsAboveMax(double.NaN).ShouldBeTrue();
        rule.IsOutOfRange(double.NaN).ShouldBeTrue();
    }

    [Fact]
    public void IsOutOfRange_AKeyWithAnUpperRelation_LeavesTheUpperSideToTheRelation()
    {
        var rule = ForecastParameterRules.ByKey["calibrationMin"];

        rule.IsOutOfRange(2000).ShouldBeFalse("the cross-field rule reports it, with its own code");
        rule.IsOutOfRange(4).ShouldBeTrue();
    }
}
