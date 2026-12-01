using System.Text.Json;
using Planner.Domain.Common;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

[Trait("UC", "UC-09")]
public class ForecastParametersTests
{
    private static ForecastParameters Default => ForecastParameters.Default;

    [Fact]
    public void Default_IsValid()
        => Default.Validate().ShouldBeEmpty();

    [Fact]
    public void Default_MatchesDocumentedValues()
    {
        Default.AlphaText.ShouldBe(0.6);
        Default.AlphaLabels.ShouldBe(0.2);
        Default.AlphaArea.ShouldBe(0.2);
        Default.NMin.ShouldBe(5);
        Default.SMin.ShouldBe(0.2);
        Default.WMax.ShouldBe(10);
        Default.EpsBorder.ShouldBe(0.05);
        Default.NCl.ShouldBe(10);
        Default.AnalogsShown.ShouldBe(10);
        Default.RiskMediumFrom.ShouldBe(0.3);
        Default.RiskHighFrom.ShouldBe(0.6);
        Default.TrustHighN.ShouldBe(15);
        Default.TrustHighRatio.ShouldBe(3);
        Default.TrustMediumN.ShouldBe(8);
        Default.TrustMediumRatio.ShouldBe(5);
        Default.TextMode.ShouldBe(TextMode.Words);
        Default.Seed.ShouldBe(42);
        Default.KMinGroup.ShouldBe(5);
    }

    /// <summary>For every numeric key: the value just inside each bound is valid and the value just outside is not.</summary>
    public static TheoryData<string, ForecastParameters, ForecastParameters> BoundaryTable() => new()
    {
        // The weights are valid one by one at their bounds (the sum rule is a separate test): the others are set to keep the sum at 1.
        { "alphaText", Default with { AlphaText = 1, AlphaLabels = 0, AlphaArea = 0 }, Default with { AlphaText = 1.01, AlphaLabels = 0, AlphaArea = 0 } },
        { "alphaLabels", Default with { AlphaText = 0, AlphaLabels = 1, AlphaArea = 0 }, Default with { AlphaText = 0, AlphaLabels = -0.01, AlphaArea = 1.01 } },
        { "alphaArea", Default with { AlphaText = 0, AlphaLabels = 0, AlphaArea = 1 }, Default with { AlphaText = 1.01, AlphaLabels = 0, AlphaArea = -0.01 } },
        { "nMin", Default with { NMin = 3 }, Default with { NMin = 2 } },
        { "nMin", Default with { NMin = 500 }, Default with { NMin = 501 } },
        { "sMin", Default with { SMin = 0 }, Default with { SMin = -0.01 } },
        { "sMin", Default with { SMin = 1 }, Default with { SMin = 1.01 } },
        { "wMax", Default with { WMax = 2 }, Default with { WMax = 1 } },
        { "wMax", Default with { WMax = 1000 }, Default with { WMax = 1001 } },
        { "epsBorder", Default with { EpsBorder = 0 }, Default with { EpsBorder = -0.01 } },
        { "epsBorder", Default with { EpsBorder = 0.5 }, Default with { EpsBorder = 0.51 } },
        { "nCl", Default with { NCl = 4 }, Default with { NCl = 3 } },
        { "nCl", Default with { NCl = 1000 }, Default with { NCl = 1001 } },
        { "analogsShown", Default with { AnalogsShown = 1 }, Default with { AnalogsShown = 0 } },
        { "analogsShown", Default with { AnalogsShown = 50 }, Default with { AnalogsShown = 51 } },
        { "riskMediumFrom", Default with { RiskMediumFrom = 0.01 }, Default with { RiskMediumFrom = 0 } },
        { "riskHighFrom", Default with { RiskHighFrom = 0.99 }, Default with { RiskHighFrom = 1 } },
        { "trustHighN", Default with { TrustHighN = 1 }, Default with { TrustHighN = 0 } },
        { "trustHighN", Default with { TrustHighN = 1000 }, Default with { TrustHighN = 1001 } },
        { "trustHighRatio", Default with { TrustHighRatio = 1 }, Default with { TrustHighRatio = 0.99 } },
        { "trustHighRatio", Default with { TrustHighRatio = 100 }, Default with { TrustHighRatio = 100.01 } },
        { "trustMediumN", Default with { TrustMediumN = 1 }, Default with { TrustMediumN = 0 } },
        { "trustMediumN", Default with { TrustMediumN = 1000 }, Default with { TrustMediumN = 1001 } },
        { "trustMediumRatio", Default with { TrustMediumRatio = 1 }, Default with { TrustMediumRatio = 0.99 } },
        { "trustMediumRatio", Default with { TrustMediumRatio = 100 }, Default with { TrustMediumRatio = 100.01 } },
        { "seed", Default with { Seed = 9007199254740991 }, Default with { Seed = 9007199254740992 } },
        { "seed", Default with { Seed = -9007199254740991 }, Default with { Seed = -9007199254740992 } },
        { "kMinGroup", Default with { KMinGroup = 3 }, Default with { KMinGroup = 2 } },
        { "kMinGroup", Default with { KMinGroup = 20 }, Default with { KMinGroup = 21 } },
    };

    [Theory]
    [MemberData(nameof(BoundaryTable))]
    public void Validate_BoundaryTable_InsideIsValidOutsideIsRejected(string field, ForecastParameters inside, ForecastParameters outside)
    {
        inside.Validate().ShouldBeEmpty($"{field}: the value on the bound must be valid");
        outside.Validate().Select(violation => violation.Field).ShouldContain(field);
    }

    [Fact]
    public void Validate_NaN_IsOutOfRange()
        => (Default with { SMin = double.NaN }).Validate().ShouldContain(new Violation("sMin", "out_of_range"));

    [Fact]
    public void Validate_WeightsMustSumToOne_WithinTheTolerance()
    {
        (Default with { AlphaText = 0.5 }).Validate().ShouldBe([new Violation("alphaText", "must_sum_to_one")]);
        (Default with { AlphaText = 0.6 + 5e-7 }).Validate().ShouldBeEmpty();
        (Default with { AlphaText = 0.6 + 2e-6 }).Validate().ShouldBe([new Violation("alphaText", "must_sum_to_one")]);
    }

    [Fact]
    public void Validate_AWeightOutOfRange_IsReportedOnceWithoutTheSumRule()
        => (Default with { AlphaText = 1.5 }).Validate().ShouldBe([new Violation("alphaText", "out_of_range")]);

    [Fact]
    public void Validate_RiskMediumNotBelowHigh_ReportsMustBeLessThanHighOnTheMediumField()
    {
        (Default with { RiskMediumFrom = 0.7, RiskHighFrom = 0.6 }).Validate()
            .ShouldBe([new Violation("riskMediumFrom", "must_be_less_than_high")]);
        (Default with { RiskMediumFrom = 0.6, RiskHighFrom = 0.6 }).Validate()
            .ShouldBe([new Violation("riskMediumFrom", "must_be_less_than_high")]);
        (Default with { RiskMediumFrom = 0.01, RiskHighFrom = 0.02 }).Validate().ShouldBeEmpty();
    }

    [Fact]
    public void Validate_UndefinedTextMode_IsRejected()
        => (Default with { TextMode = (TextMode)7 }).Validate().ShouldContain(new Violation("textMode", "out_of_range"));

    [Fact]
    public void Validate_TheSeedIsAnyIntegerADoubleHoldsExactly()
    {
        (Default with { Seed = 0 }).Validate().ShouldBeEmpty();
        (Default with { Seed = -1 }).Validate().ShouldBeEmpty();
        (Default with { Seed = long.MaxValue }).Validate().ShouldContain(new Violation("seed", "out_of_range"));
        (Default with { Seed = -1 }).SeedToBits().ShouldBe(ulong.MaxValue);
    }

    [Fact]
    public void AuditActions_ContainProjectDeleted_AndTheCodeIsStable()
    {
        Planner.Domain.Auditing.AuditActions.ProjectDeleted.ShouldBe("project.deleted");
        Planner.Domain.Auditing.AuditActions.All.ShouldContain("project.deleted");
    }

    [Fact]
    public void Hash_IsStableAcrossInstances()
    {
        Default.Hash().ShouldBe((Default with { }).Hash());
        Default.Hash().Length.ShouldBe(64);
    }

    [Fact]
    public void Hash_ChangesWithAnyValue()
    {
        var hashes = new[]
        {
            Default.Hash(),
            (Default with { NCl = 11 }).Hash(),
            (Default with { Seed = 43 }).Hash(),
            (Default with { TextMode = TextMode.Claude }).Hash(),
            (Default with { AlphaText = 0.7, AlphaLabels = 0.1 }).Hash(),
        };

        hashes.Distinct().Count().ShouldBe(hashes.Length);
    }

    [Fact]
    public void CanonicalJson_IsDeterministicCamelCaseInDeclarationOrder()
    {
        var json = Default.CanonicalJson();

        json.ShouldBe(Default.CanonicalJson());
        using var document = JsonDocument.Parse(json);
        document.RootElement.EnumerateObject().Select(p => p.Name).ShouldBe(
        [
            "alphaText", "alphaLabels", "alphaArea", "nMin", "sMin", "wMax", "epsBorder", "nCl", "analogsShown",
            "riskMediumFrom", "riskHighFrom", "trustHighN", "trustHighRatio", "trustMediumN", "trustMediumRatio",
            "textMode", "seed", "kMinGroup",
        ]);
        document.RootElement.GetProperty("textMode").GetString().ShouldBe("words");
        document.RootElement.GetProperty("seed").GetInt64().ShouldBe(42);
        json.ShouldNotContain(" ");
    }
}
