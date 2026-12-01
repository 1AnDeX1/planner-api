using System.Text.Json;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

/// <summary>The table of bounds that both <see cref="ForecastParameters.Validate"/> and the API read: it must say what the type has.</summary>
[Trait("UC", "UC-09")]
public class ForecastParameterRulesTests
{
    private static ForecastParameters Default => ForecastParameters.Default;

    /// <summary>The keys that have no numeric range: an enumeration.</summary>
    private static readonly string[] KeysWithoutARule = ["textMode"];

    [Fact]
    public void Rules_CoverEveryNumericParameterOfTheType_InTheOrderOfTheType()
    {
        using var document = JsonDocument.Parse(Default.CanonicalJson());
        var keys = document.RootElement.EnumerateObject().Select(p => p.Name).Where(name => !KeysWithoutARule.Contains(name)).ToList();

        ForecastParameterRules.All.Select(rule => rule.Key).ShouldBe(keys);
    }

    [Fact]
    public void Rules_HaveUniqueKeys()
        => ForecastParameterRules.All.Select(rule => rule.Key).Distinct().Count().ShouldBe(ForecastParameterRules.All.Count);

    [Fact]
    public void Rules_ReadTheValuesTheCanonicalJsonHas()
    {
        var changed = Default with
        {
            NMin = 7, SMin = 0.3, WMax = 12, EpsBorder = 0.1, NCl = 12, AnalogsShown = 6, TrustHighN = 20, TrustHighRatio = 4,
            TrustMediumN = 9, TrustMediumRatio = 6, KMinGroup = 5, AlphaText = 0.5, AlphaLabels = 0.3, AlphaArea = 0.2, TextMode = TextMode.Claude,
        };
        using var document = JsonDocument.Parse(changed.CanonicalJson());

        foreach (var rule in ForecastParameterRules.All)
        {
            rule.Get(changed).ShouldBe(document.RootElement.GetProperty(rule.Key).GetDouble(), rule.Key);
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
    public void EveryBound_IsAnIntervalAndItsRelationsPointAtKeysOfTheTable()
    {
        foreach (var rule in ForecastParameterRules.All)
        {
            rule.Min.ShouldBeLessThan(rule.Max, rule.Key);

            if (rule.MustBeLessThan is { } other)
            {
                ForecastParameterRules.ByKey.ContainsKey(other).ShouldBeTrue($"{rule.Key} refers to {other}");
            }
        }
    }

    [Theory]
    [InlineData("riskMediumFrom", true, true)]
    [InlineData("riskHighFrom", true, true)]
    [InlineData("sMin", false, false)]
    [InlineData("epsBorder", false, false)]
    public void ExclusiveBounds_AreThoseOfTheDocumentedIntervals(string key, bool minExclusive, bool maxExclusive)
    {
        var rule = ForecastParameterRules.ByKey[key];

        rule.MinExclusive.ShouldBe(minExclusive);
        rule.MaxExclusive.ShouldBe(maxExclusive);
    }

    [Fact]
    public void Relations_AreTheCrossFieldRulesOfValidation()
        => ForecastParameterRules.All.Where(rule => rule.MustBeLessThan is not null).Select(rule => (rule.Key, rule.MustBeLessThan))
            .ShouldBe([("riskMediumFrom", "riskHighFrom")]);

    [Fact]
    public void IsOutOfRange_NaNIsOutsideBothSides()
    {
        var rule = ForecastParameterRules.ByKey["sMin"];

        rule.IsBelowMin(double.NaN).ShouldBeTrue();
        rule.IsAboveMax(double.NaN).ShouldBeTrue();
        rule.IsOutOfRange(double.NaN).ShouldBeTrue();
    }
}
