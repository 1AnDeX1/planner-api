using System.Text.Json;
using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

public class ForecastParametersTests
{
    private static ForecastParameters Default => ForecastParameters.Default;

    [Fact]
    public void Default_IsValid()
        => Default.Validate().ShouldBeEmpty();

    [Fact]
    public void Default_MatchesDocumentedValues()
    {
        Default.TauDays.ShouldBe(365);
        Default.Kappa.ShouldBe(5);
        Default.K.ShouldBe(10);
        Default.Omega.ShouldBe(new Omega(1, 1, 1, 1, 2));
        Default.NMin.ShouldBe(20);
        Default.WMax.ShouldBe(20);
        Default.NominalCoverage.ShouldBe(0.70);
        Default.KMinGroup.ShouldBe(3);
        Default.Ridge.ShouldBe(1e-9);
    }

    public static TheoryData<string, ForecastParameters> OutOfRange() => new()
    {
        { "tauDays", Default with { TauDays = 6 } },
        { "tauDays", Default with { TauDays = 3651 } },
        { "kappa", Default with { Kappa = 0.4 } },
        { "kappa", Default with { Kappa = 50.1 } },
        { "k", Default with { K = 2 } },
        { "k", Default with { K = 51 } },
        { "omega.type", Default with { Omega = Default.Omega with { Type = 0 } } },
        { "omega.type", Default with { Omega = Default.Omega with { Type = 10.5 } } },
        { "omega.labels", Default with { Omega = Default.Omega with { Labels = -1 } } },
        { "omega.components", Default with { Omega = Default.Omega with { Components = 11 } } },
        { "omega.complexity", Default with { Omega = Default.Omega with { Complexity = 10.1 } } },
        { "omega.text", Default with { Omega = Default.Omega with { Text = -0.1 } } },
        { "kernelMinBandwidth", Default with { KernelMinBandwidth = 0 } },
        { "kernelMinBandwidth", Default with { KernelMinBandwidth = 1.1 } },
        { "nEffMin", Default with { NEffMin = 1 } },
        { "nEffMin", Default with { NEffMin = 11 } },
        { "nMin", Default with { NMin = 4 } },
        { "nMin", Default with { NMin = 501 } },
        { "wMax", Default with { WMax = 1 } },
        { "wMax", Default with { WMax = 101 } },
        { "nominalCoverage", Default with { NominalCoverage = 0.49 } },
        { "nominalCoverage", Default with { NominalCoverage = 0.96 } },
        { "calibrationWindow", Default with { CalibrationWindow = 9 } },
        { "calibrationWindow", Default with { CalibrationWindow = 1001 } },
        { "calibrationMin", Default with { CalibrationMin = 4 } },
        { "trustHighFrom", Default with { TrustHighFrom = 1 } },
        { "trustMediumFrom", Default with { TrustMediumFrom = 0 } },
        { "riskMediumFrom", Default with { RiskMediumFrom = 1 } },
        { "riskHighFrom", Default with { RiskHighFrom = 0 } },
        { "rhoDefault", Default with { RhoDefault = 1 } },
        { "rhoDefault", Default with { RhoDefault = -0.1 } },
        { "rhoMinGroups", Default with { RhoMinGroups = 1 } },
        { "rhoMinGroups", Default with { RhoMinGroups = 51 } },
        { "rhoWindow", Default with { RhoWindow = 19 } },
        { "rhoWindow", Default with { RhoWindow = 1001 } },
        { "mcRuns", Default with { McRuns = 999 } },
        { "mcRuns", Default with { McRuns = 100001 } },
        { "lambda", Default with { Lambda = -0.1 } },
        { "lambda", Default with { Lambda = 1.1 } },
        { "kMinGroup", Default with { KMinGroup = 2 } },
        { "kMinGroup", Default with { KMinGroup = 21 } },
        { "minTypeCount", Default with { MinTypeCount = 0 } },
        { "minTypeCount", Default with { MinTypeCount = 51 } },
        { "ridge", Default with { Ridge = 1e-13 } },
        { "ridge", Default with { Ridge = 1e-2 } },
        { "kappa", Default with { Kappa = double.NaN } },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void Validate_ValueOutsideBounds_ReportsOutOfRange(string field, ForecastParameters parameters)
        => parameters.Validate().ShouldContain(new Violation(field, "out_of_range"));

    [Fact]
    public void Validate_TauDaysNull_MeansInfinityAndIsValid()
        => (Default with { TauDays = null }).Validate().ShouldBeEmpty();

    [Fact]
    public void Validate_BoundaryValues_AreValid()
    {
        var boundary = Default with
        {
            TauDays = 7,
            Kappa = 0.5,
            K = 3,
            Omega = new Omega(10, 0, 0, 0, 10),
            NEffMin = 2,
            NMin = 5,
            WMax = 100,
            NominalCoverage = 0.95,
            CalibrationWindow = 10,
            CalibrationMin = 10,
            RhoDefault = 0,
            McRuns = 100000,
            Lambda = 1,
            KMinGroup = 20,
            MinTypeCount = 1,
            Ridge = 1e-12,
        };

        boundary.Validate().ShouldBeEmpty();
    }

    [Fact]
    public void Validate_AllOmegaWeightsZero_IsInvalid()
    {
        var violations = (Default with { Omega = new Omega(0, 0, 0, 0, 0) }).Validate();

        violations.ShouldContain(new Violation("omega", "invalid"));
        violations.ShouldContain(new Violation("omega.type", "out_of_range"));
    }

    [Fact]
    public void Validate_TrustMediumNotBelowHigh_ReportsMustBeLessThanHighOnTheMediumField()
    {
        (Default with { TrustMediumFrom = 0.6, TrustHighFrom = 0.6 }).Validate()
            .ShouldBe([new Violation("trustMediumFrom", "must_be_less_than_high")]);
        (Default with { TrustMediumFrom = 0.7, TrustHighFrom = 0.6 }).Validate()
            .ShouldBe([new Violation("trustMediumFrom", "must_be_less_than_high")]);
    }

    [Fact]
    public void Validate_RiskMediumNotBelowHigh_ReportsMustBeLessThanHighOnTheMediumField()
    {
        (Default with { RiskMediumFrom = 0.7, RiskHighFrom = 0.6 }).Validate()
            .ShouldBe([new Violation("riskMediumFrom", "must_be_less_than_high")]);
        (Default with { RiskMediumFrom = 0.6, RiskHighFrom = 0.6 }).Validate()
            .ShouldBe([new Violation("riskMediumFrom", "must_be_less_than_high")]);
    }

    [Fact]
    public void Validate_MediumJustBelowHigh_IsValid()
    {
        (Default with { TrustMediumFrom = 0.59, TrustHighFrom = 0.6 }).Validate().ShouldBeEmpty();
        (Default with { RiskMediumFrom = 0.01, RiskHighFrom = 0.02 }).Validate().ShouldBeEmpty();
    }

    [Fact]
    public void Validate_CalibrationMinAboveWindow_ReportsMustNotExceedWindow()
    {
        (Default with { CalibrationMin = 61 }).Validate()
            .ShouldBe([new Violation("calibrationMin", "must_not_exceed_window")]);
        (Default with { CalibrationWindow = 30, CalibrationMin = 31 }).Validate()
            .ShouldBe([new Violation("calibrationMin", "must_not_exceed_window")]);
    }

    [Fact]
    public void Validate_CalibrationMinEqualToWindow_IsValid()
    {
        (Default with { CalibrationWindow = 40, CalibrationMin = 40 }).Validate().ShouldBeEmpty();
        (Default with { CalibrationWindow = 1000, CalibrationMin = 1000 }).Validate().ShouldBeEmpty();
    }

    [Fact]
    public void Validate_BadWindowAndMin_AreReportedOnceEach_WithoutTheCrossFieldRule()
    {
        // The window is out of range itself: the min is not compared with a meaningless window.
        var violations = (Default with { CalibrationWindow = 9, CalibrationMin = 20 }).Validate();

        violations.ShouldBe([new Violation("calibrationWindow", "out_of_range")]);
    }

    /// <summary>For every key: the value just inside each bound is valid and the value just outside is not.</summary>
    public static TheoryData<string, ForecastParameters, ForecastParameters> BoundaryTable() => new()
    {
        { "tauDays", Default with { TauDays = 7 }, Default with { TauDays = 6 } },
        { "tauDays", Default with { TauDays = 3650 }, Default with { TauDays = 3651 } },
        { "kappa", Default with { Kappa = 0.5 }, Default with { Kappa = 0.49 } },
        { "kappa", Default with { Kappa = 50 }, Default with { Kappa = 50.01 } },
        { "k", Default with { K = 3 }, Default with { K = 2 } },
        { "k", Default with { K = 50 }, Default with { K = 51 } },
        { "omega.text", Default with { Omega = Default.Omega with { Text = 0 } }, Default with { Omega = Default.Omega with { Text = -0.01 } } },
        { "omega.text", Default with { Omega = Default.Omega with { Text = 10 } }, Default with { Omega = Default.Omega with { Text = 10.01 } } },
        { "omega.type", Default with { Omega = Default.Omega with { Type = 0.01 } }, Default with { Omega = Default.Omega with { Type = 0 } } },
        { "omega.type", Default with { Omega = Default.Omega with { Type = 10 } }, Default with { Omega = Default.Omega with { Type = 10.01 } } },
        { "kernelMinBandwidth", Default with { KernelMinBandwidth = 1e-9 }, Default with { KernelMinBandwidth = 0 } },
        { "kernelMinBandwidth", Default with { KernelMinBandwidth = 1 }, Default with { KernelMinBandwidth = 1.0001 } },
        { "nEffMin", Default with { NEffMin = 2 }, Default with { NEffMin = 1 } },
        { "nEffMin", Default with { NEffMin = 10 }, Default with { NEffMin = 11 } },
        { "nMin", Default with { NMin = 5 }, Default with { NMin = 4 } },
        { "nMin", Default with { NMin = 500 }, Default with { NMin = 501 } },
        { "wMax", Default with { WMax = 2 }, Default with { WMax = 1 } },
        { "wMax", Default with { WMax = 100 }, Default with { WMax = 101 } },
        { "nominalCoverage", Default with { NominalCoverage = 0.5 }, Default with { NominalCoverage = 0.4999 } },
        { "nominalCoverage", Default with { NominalCoverage = 0.95 }, Default with { NominalCoverage = 0.9501 } },
        { "calibrationWindow", Default with { CalibrationWindow = 10, CalibrationMin = 10 }, Default with { CalibrationWindow = 9 } },
        { "calibrationWindow", Default with { CalibrationWindow = 1000 }, Default with { CalibrationWindow = 1001 } },
        { "calibrationMin", Default with { CalibrationMin = 5 }, Default with { CalibrationMin = 4 } },
        { "trustHighFrom", Default with { TrustHighFrom = 0.99 }, Default with { TrustHighFrom = 1 } },
        { "trustHighFrom", Default with { TrustHighFrom = 0.31 }, Default with { TrustHighFrom = 0 } },
        { "trustMediumFrom", Default with { TrustMediumFrom = 0.01 }, Default with { TrustMediumFrom = 0 } },
        { "riskMediumFrom", Default with { RiskMediumFrom = 0.01 }, Default with { RiskMediumFrom = 0 } },
        { "riskHighFrom", Default with { RiskHighFrom = 0.99 }, Default with { RiskHighFrom = 1 } },
        { "rhoDefault", Default with { RhoDefault = 0 }, Default with { RhoDefault = -0.0001 } },
        { "rhoDefault", Default with { RhoDefault = 0.9999 }, Default with { RhoDefault = 1 } },
        { "rhoMinGroups", Default with { RhoMinGroups = 2 }, Default with { RhoMinGroups = 1 } },
        { "rhoMinGroups", Default with { RhoMinGroups = 50 }, Default with { RhoMinGroups = 51 } },
        { "rhoWindow", Default with { RhoWindow = 20 }, Default with { RhoWindow = 19 } },
        { "rhoWindow", Default with { RhoWindow = 1000 }, Default with { RhoWindow = 1001 } },
        { "mcRuns", Default with { McRuns = 1000 }, Default with { McRuns = 999 } },
        { "mcRuns", Default with { McRuns = 100000 }, Default with { McRuns = 100001 } },
        { "lambda", Default with { Lambda = 0 }, Default with { Lambda = -0.01 } },
        { "lambda", Default with { Lambda = 1 }, Default with { Lambda = 1.01 } },
        { "kMinGroup", Default with { KMinGroup = 3 }, Default with { KMinGroup = 2 } },
        { "kMinGroup", Default with { KMinGroup = 20 }, Default with { KMinGroup = 21 } },
        { "minTypeCount", Default with { MinTypeCount = 1 }, Default with { MinTypeCount = 0 } },
        { "minTypeCount", Default with { MinTypeCount = 50 }, Default with { MinTypeCount = 51 } },
        { "ridge", Default with { Ridge = 1e-12 }, Default with { Ridge = 9e-13 } },
        { "ridge", Default with { Ridge = 1e-3 }, Default with { Ridge = 1.1e-3 } },
    };

    [Theory]
    [MemberData(nameof(BoundaryTable))]
    public void Validate_BoundaryTable_InsideIsValidOutsideIsRejected(string field, ForecastParameters inside, ForecastParameters outside)
    {
        inside.Validate().ShouldBeEmpty($"{field}: the value on the bound must be valid");
        outside.Validate().Select(violation => violation.Field).ShouldContain(field);
    }

    [Fact]
    public void Validate_NullOmega_IsRequired()
        => (Default with { Omega = null! }).Validate().ShouldContain(new Violation("omega", "required"));

    [Fact]
    public void Validate_OnlyTypeNonZero_IsValid()
        => (Default with { Omega = new Omega(1, 0, 0, 0, 0) }).Validate().ShouldBeEmpty();

    [Fact]
    public void Validate_TypeZeroWithOtherWeights_RejectsOnlyType()
        => (Default with { Omega = new Omega(0, 1, 1, 1, 2) }).Validate()
            .ShouldBe([new Violation("omega.type", "out_of_range")]);

    [Theory]
    [InlineData(null, true)]
    [InlineData(7, true)]
    [InlineData(365, true)]
    [InlineData(6, false)]
    public void Validate_TauDays_NullMeansInfinity_SevenIsTheLowestFiniteValue(int? tauDays, bool valid)
        => (Default with { TauDays = tauDays }).Validate().Count.ShouldBe(valid ? 0 : 1);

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
            (Default with { K = 11 }).Hash(),
            (Default with { TauDays = null }).Hash(),
            (Default with { Omega = Default.Omega with { Text = 3 } }).Hash(),
            (Default with { Ridge = 1e-8 }).Hash(),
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
            "tauDays", "kappa", "k", "omega", "kernelMinBandwidth", "nEffMin", "nMin", "wMax", "nominalCoverage",
            "calibrationWindow", "calibrationMin", "trustHighFrom", "trustMediumFrom", "riskMediumFrom", "riskHighFrom",
            "rhoDefault", "rhoMinGroups", "rhoWindow", "mcRuns", "lambda", "kMinGroup", "minTypeCount", "ridge",
        ]);
        document.RootElement.GetProperty("omega").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["type", "labels", "components", "complexity", "text"]);
        document.RootElement.GetProperty("tauDays").GetInt32().ShouldBe(365);
        json.ShouldNotContain(" ");
    }

    [Fact]
    public void CanonicalJson_NullTauDays_IsWrittenAsNull()
    {
        using var document = JsonDocument.Parse((Default with { TauDays = null }).CanonicalJson());

        document.RootElement.GetProperty("tauDays").ValueKind.ShouldBe(JsonValueKind.Null);
    }
}
