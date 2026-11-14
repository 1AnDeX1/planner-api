using Planner.Domain.Common;
using Planner.Domain.Forecasting.Engines;

namespace Planner.Domain.UnitTests.Forecasting;

public class SimpleEngineSettingsTests
{
    [Fact]
    public void Default_IsTheDocumentedOneAndValid()
    {
        SimpleEngineSettings.Default.ShouldBe(new SimpleEngineSettings(0.05, 6.0, 0.6, 3.0, 0.4));
        SimpleEngineSettings.Default.Validate().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.1)]
    [InlineData(1.0001)]
    [InlineData(double.NaN)]
    public void Validate_MinWeightOutsideZeroToOne_IsRejected(double minWeight)
        => (SimpleEngineSettings.Default with { MinWeight = minWeight }).Validate()
            .ShouldBe([new Violation("minWeight", "out_of_range")]);

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.0001)]
    public void Validate_MinWeightInsideTheRange_IsAccepted(double minWeight)
        => (SimpleEngineSettings.Default with { MinWeight = minWeight }).Validate().ShouldBeEmpty();

    [Fact]
    public void Validate_NegativeThresholds_AreRejectedByName()
    {
        var settings = new SimpleEngineSettings(0.05, -1, -0.1, -2, -0.3);

        settings.Validate().Select(v => v.Field)
            .ShouldBe(["highNEff", "highMeanSimilarity", "mediumNEff", "mediumMeanSimilarity"], ignoreOrder: true);
    }

    [Fact]
    public void Validate_ZeroThresholds_AreAccepted()
        => new SimpleEngineSettings(0.05, 0, 0, 0, 0).Validate().ShouldBeEmpty();

    [Fact]
    public void Validate_HighNEffBelowMediumNEff_IsRejected()
        => (SimpleEngineSettings.Default with { HighNEff = 2, MediumNEff = 3 }).Validate()
            .ShouldBe([new Violation("highNEff", "out_of_range")]);

    [Fact]
    public void Validate_HighNEffEqualToMediumNEff_IsAccepted()
        => (SimpleEngineSettings.Default with { HighNEff = 3, MediumNEff = 3 }).Validate().ShouldBeEmpty();
}
