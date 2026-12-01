using Planner.Domain.Common;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Statistics;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Predictions;

/// <summary>Plan 16: the sample a forecast keeps, and the one rule that turns it into its percentiles.</summary>
[Trait("Plan", "16")]
public class PredictionSampleTests
{
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly Guid Author = Guid.CreateVersion7();
    private static readonly ForecastParameters Parameters = ForecastParameters.Default with { NCl = 1000, AnalogsShown = 3 };
    private static readonly PredictionInput Input = new("Export", null, "story", [], [], 300);

    private static List<HistoricalIssue> History()
        => [.. Enumerable.Range(0, 12).Select(i => Issue($"P-{i:000}", tokens: ["export", "report", $"w{i}"], daysBeforeAsOf: 2 + i, minutes: 300 - (i * 10)))];

    private static ForecastResult Result(List<HistoricalIssue> history, IEnumerable<Guid>? excluded = null)
        => Run(Request(tokens: ["export", "report"], excluded: excluded), history, Parameters);

    private static Prediction Create(ForecastResult result)
        => Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, result, UserActions.None, AsOf);

    [Fact]
    public void TheEngine_ReturnsTheTimesOfEveryAnalog_InAscendingOrder_NotOnlyOfTheShownOnes()
    {
        var history = History();

        var result = Result(history);

        result.Analogs.Count.ShouldBe(3);
        result.SampleMinutes.ShouldBe(history.Select(issue => issue.TargetMinutes).Order());
        result.SampleMinutes!.Count.ShouldBe(result.AnalogCount);
        new PercentileRange(result.P15Minutes!.Value, result.P50Minutes!.Value, result.P85Minutes!.Value)
            .ShouldBe(SamplePercentiles.Of(result.SampleMinutes));
    }

    [Fact]
    public void ARefusal_HasNoSample()
    {
        var result = Run(Request(tokens: ["export"]), History(), Parameters with { NMin = 100 });

        result.Status.ShouldBe(ForecastStatus.Abstained);
        result.SampleMinutes.ShouldBeNull();
        Create(result).SampleMinutes.ShouldBeNull();
    }

    [Fact]
    public void AForecast_KeepsTheSample_AndARecalculationReplacesIt()
    {
        var history = History();
        var prediction = Create(Result(history));
        prediction.SampleMinutes!.Count.ShouldBe(12);

        var without = Result(history, excluded: [history[0].Id]);
        prediction.Recalculate(Input, 1, without, UserActions.None, AsOf.AddHours(1));

        prediction.SampleMinutes.ShouldBe(history.Skip(1).Select(issue => issue.TargetMinutes).Order());

        var refusal = Result(history, excluded: history.Select(issue => issue.Id));
        prediction.Recalculate(Input, 1, refusal, UserActions.None, AsOf.AddHours(2));

        prediction.SampleMinutes.ShouldBeNull();
    }

    [Fact]
    public void ASampleThatDoesNotMatchTheResult_IsRefused()
    {
        var result = Result(History());
        var sample = result.SampleMinutes!.ToArray();

        Should.Throw<DomainException>(() => Create(result with { SampleMinutes = sample[1..] }));
        Should.Throw<DomainException>(() => Create(result with { SampleMinutes = [.. sample.Reverse<int>()] }));
        Should.Throw<DomainException>(() => Create(result with { SampleMinutes = [0, .. sample[1..]] }));

        var refusal = Run(Request(tokens: ["export"]), History(), Parameters with { NMin = 100 });
        Should.Throw<DomainException>(() => Create(refusal with { SampleMinutes = new int[refusal.AnalogCount] }));
    }

    [Theory]
    [InlineData(new[] { 10 }, 10, 10, 10)]
    [InlineData(new[] { 10, 20 }, 12, 15, 19)]
    [InlineData(new[] { 1, 1, 1 }, 1, 1, 1)]
    [InlineData(new[] { 100, 200, 300, 400, 500 }, 160, 300, 440)]
    public void ThePercentiles_AreOfTypeSeven_RoundedHalfAwayFromZero(int[] sample, int p15, int p50, int p85)
        => SamplePercentiles.Of(sample).ShouldBe(new PercentileRange(p15, p50, p85));
}
