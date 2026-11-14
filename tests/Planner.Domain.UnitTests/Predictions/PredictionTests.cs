using Planner.Domain.Common;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Predictions;

public class PredictionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 9, 30, 0, TimeSpan.FromHours(2));
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly Guid Author = Guid.CreateVersion7();
    private static readonly SimpleForecastEngine Engine = new(SimpleEngineSettings.Default);

    private static readonly ForecastParameters Parameters = ForecastParameters.Default with { NMin = 5 };

    private static readonly PredictionInput Input = new(
        "Export of reports to Excel", "Large projects", "story", ["export"], ["excel"], 5, 300);

    private static List<HistoricalIssue> History(int count = 25)
        => [.. Enumerable.Range(0, count).Select(i => Issue(
            $"P-{i:000}",
            "story",
            ["export"],
            ["excel"],
            5,
            ["export", "report", $"w{i}"],
            daysBeforeAsOf: 2 + i,
            activeMinutes: 200 + (i * 10),
            estimate: 180 + i))];

    private static ForecastRequest RequestFor(PredictionInput input, IEnumerable<Guid>? excluded = null, int? estimate = null)
        => Request(input.IssueType, [.. input.Components], [.. input.Labels], input.Complexity, ["export", "report"], estimate ?? input.UserEstimateMinutes, excluded: excluded);

    private static ForecastResult OkResult(List<HistoricalIssue> history, IEnumerable<Guid>? excluded = null, int? estimate = null)
        => Engine.Run(RequestFor(Input, excluded, estimate), Snapshot(history), Parameters);

    private static ForecastResult AbstainedResult(List<HistoricalIssue> history)
        => Engine.Run(RequestFor(Input), Snapshot(history), Parameters with { NMin = 500 });

    private static Dictionary<Guid, ExclusionInfo> NoExclusions() => [];

    [Fact]
    public void Create_Ok_CopiesTheInputTheResultAndTheAnalogs()
    {
        var history = History();
        var result = OkResult(history);

        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 7, AsOf, result, NoExclusions(), Now);

        prediction.ProjectId.ShouldBe(ProjectId);
        prediction.CreatedByUserId.ShouldBe(Author);
        prediction.Revision.ShouldBe(1);
        prediction.PreviousResult.ShouldBeNull();
        prediction.CreatedAt.ShouldBe(Now.ToUniversalTime());
        prediction.CreatedAt.Offset.ShouldBe(TimeSpan.Zero);
        prediction.UpdatedAt.ShouldBe(prediction.CreatedAt);
        prediction.AsOf.ShouldBe(AsOf);
        prediction.Title.ShouldBe(Input.Title);
        prediction.Description.ShouldBe(Input.Description);
        prediction.IssueType.ShouldBe("story");
        prediction.Components.ShouldBe(["export"]);
        prediction.Labels.ShouldBe(["excel"]);
        prediction.Complexity.ShouldBe(5);
        prediction.UserEstimateMinutes.ShouldBe(300);

        prediction.Status.ShouldBe(ForecastStatus.Ok);
        prediction.AbstainReason.ShouldBeNull();
        prediction.P15Minutes.ShouldBe(result.P15Minutes);
        prediction.P50Minutes.ShouldBe(result.P50Minutes);
        prediction.P85Minutes.ShouldBe(result.P85Minutes);
        prediction.Source.ShouldBe(ForecastSource.Simple);
        prediction.Confidence.ShouldBe(result.Confidence);
        prediction.Z.ShouldBeNull();
        prediction.Breakdown.ShouldBeNull();
        prediction.Calibrated.ShouldBeFalse();
        prediction.CalibrationQHat.ShouldBeNull();
        prediction.CalibrationSampleSize.ShouldBeNull();
        prediction.RiskLevel.ShouldBe(result.Risk!.Level);
        prediction.RiskExceedProbability.ShouldBe(result.Risk.ExceedProbability);
        prediction.EffectiveAnalogCount.ShouldBe(result.EffectiveAnalogCount);
        prediction.UsableIssueCount.ShouldBe(25);
        prediction.Engine.ShouldBe("simple");
        prediction.ModelVersion.ShouldBe("simple-1.0");
        prediction.IndexVersion.ShouldBe(7);

        prediction.Parameters.ShouldBe(Parameters);
        prediction.ParamsHash.ShouldBe(Parameters.Hash());

        prediction.Analogs.Count.ShouldBe(10);
        prediction.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Analog && a.PredictionId == prediction.Id);
        prediction.Analogs.Sum(a => a.Weight).ShouldBe(1.0, 1e-12);
        var first = prediction.Analogs.OrderBy(a => a.Rank).First();
        var source = history.Single(h => h.Id == first.AnalogIssueId);
        first.ActiveMinutes.ShouldBe(source.ActiveMinutes);
        first.OriginalEstimateMinutes.ShouldBe(source.OriginalEstimateMinutes);
        first.CompletedAt.ShouldBe(source.CompletedAt);
        first.WhySimilar.ShouldNotBeEmpty();
        first.Contribution.ShouldNotBeNull();
        prediction.LinkedExternalKey.ShouldBeNull();
        prediction.ActualActiveMinutes.ShouldBeNull();
    }

    [Fact]
    public void Create_Ok_KeepsExcludedAnalogsWithTheirReasonAndNote()
    {
        var history = History();
        var firstId = OkResult(history).Analogs[0].IssueId;
        var result = OkResult(history, excluded: [firstId]);
        var exclusions = new Dictionary<Guid, ExclusionInfo> { [firstId] = new(ExclusionReason.Anomaly, "one-off migration") };

        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, result, exclusions, Now);

        var excluded = prediction.Analogs.Single(a => a.AnalogIssueId == firstId);
        excluded.ExcludedByUser.ShouldBeTrue();
        excluded.Weight.ShouldBe(0.0);
        excluded.ExclusionReason.ShouldBe(ExclusionReason.Anomaly);
        excluded.ExclusionNote.ShouldBe("one-off migration");
        prediction.Analogs.Where(a => a.AnalogIssueId != firstId).ShouldAllBe(a => !a.ExcludedByUser && a.ExclusionReason == null && a.ExclusionNote == null);
    }

    [Fact]
    public void Create_Abstained_KeepsTheNearestIssuesAsNearestRows()
    {
        var result = AbstainedResult(History());

        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, result, NoExclusions(), Now);

        prediction.Status.ShouldBe(ForecastStatus.Abstained);
        prediction.AbstainReason.ShouldBe(AbstainReason.TooFewIssues);
        prediction.P15Minutes.ShouldBeNull();
        prediction.P50Minutes.ShouldBeNull();
        prediction.P85Minutes.ShouldBeNull();
        prediction.Source.ShouldBeNull();
        prediction.Confidence.ShouldBeNull();
        prediction.RiskLevel.ShouldBeNull();
        prediction.RiskExceedProbability.ShouldBeNull();
        prediction.EffectiveAnalogCount.ShouldBe(0.0);
        prediction.UsableIssueCount.ShouldBe(25);

        prediction.Analogs.Count.ShouldBe(5);
        prediction.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Nearest && a.Weight == 0.0 && !a.ExcludedByUser && !a.AddedManually && a.Contribution == null);
        prediction.Analogs.ShouldAllBe(a => a.WhySimilar.Count == 0);
        prediction.Analogs.Select(a => a.Rank).Order().ShouldBe([1, 2, 3, 4, 5]);
    }

    [Fact]
    public void Create_ParameterSnapshot_IsTheParametersGivenNotAReference()
    {
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()), NoExclusions(), Now);

        // The stored hash is the hash of the stored parameters, which is what makes the record reproducible.
        prediction.Parameters.Hash().ShouldBe(prediction.ParamsHash);
        prediction.ParamsHash.ShouldNotBe(ForecastParameters.Default.Hash());
    }

    [Fact]
    public void Create_ComplexityOutOfRange_Throws()
    {
        var result = OkResult(History());

        Should.Throw<DomainException>(() => Prediction.Create(ProjectId, Author, Input with { Complexity = 0 }, Parameters, 1, AsOf, result, NoExclusions(), Now));
        Should.Throw<DomainException>(() => Prediction.Create(ProjectId, Author, Input with { Complexity = 11 }, Parameters, 1, AsOf, result, NoExclusions(), Now));
        Should.NotThrow(() => Prediction.Create(ProjectId, Author, Input with { Complexity = 10 }, Parameters, 1, AsOf, result, NoExclusions(), Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Create_NonPositiveEstimate_Throws(int estimate)
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input with { UserEstimateMinutes = estimate }, Parameters, 1, AsOf, OkResult(History()), NoExclusions(), Now));

    [Fact]
    public void Create_BlankTitle_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input with { Title = "  " }, Parameters, 1, AsOf, OkResult(History()), NoExclusions(), Now));

    [Fact]
    public void Create_EmptyIds_Throw()
    {
        var result = OkResult(History());

        Should.Throw<DomainException>(() => Prediction.Create(Guid.Empty, Author, Input, Parameters, 1, AsOf, result, NoExclusions(), Now));
        Should.Throw<DomainException>(() => Prediction.Create(ProjectId, Guid.Empty, Input, Parameters, 1, AsOf, result, NoExclusions(), Now));
    }

    [Fact]
    public void Create_OkWithoutMedian_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()) with { P50Minutes = null }, NoExclusions(), Now));

    [Fact]
    public void Create_AbstainedWithMedian_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, AbstainedResult(History()) with { P50Minutes = 100, P15Minutes = 90, P85Minutes = 110 }, NoExclusions(), Now));

    [Fact]
    public void Create_AbstainedWithoutReason_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, AbstainedResult(History()) with { AbstainReason = null }, NoExclusions(), Now));

    [Fact]
    public void Create_OkWithAReason_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()) with { AbstainReason = AbstainReason.NoHistory }, NoExclusions(), Now));

    [Fact]
    public void Create_DecreasingPercentiles_Throw()
    {
        var result = OkResult(History());

        Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, result with { P15Minutes = result.P50Minutes + 1 }, NoExclusions(), Now));
        Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, result with { P85Minutes = result.P50Minutes - 1 }, NoExclusions(), Now));
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void Create_RiskProbabilityOutsideZeroToOne_Throws(double probability)
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf,
            OkResult(History()) with { Risk = new RiskAssessment(probability, RiskLevel.High) }, NoExclusions(), Now));

    [Fact]
    public void Recalculate_RaisesTheRevision_KeepsThePreviousNumbers_AndSwapsTheAnalogs()
    {
        var history = History();
        var first = OkResult(history);
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, first, NoExclusions(), Now);
        var excludedId = first.Analogs[0].IssueId;
        var second = OkResult(history, excluded: [excludedId], estimate: 240);
        var later = Now.AddMinutes(5);

        prediction.Recalculate(
            prediction.ToInput() with { UserEstimateMinutes = 240 },
            indexVersion: 2,
            second,
            new Dictionary<Guid, ExclusionInfo> { [excludedId] = new(ExclusionReason.TooOld, null) },
            later);

        prediction.Revision.ShouldBe(2);
        prediction.UpdatedAt.ShouldBe(later.ToUniversalTime());
        prediction.CreatedAt.ShouldBe(Now.ToUniversalTime());
        prediction.IndexVersion.ShouldBe(2);
        prediction.UserEstimateMinutes.ShouldBe(240);
        prediction.P50Minutes.ShouldBe(second.P50Minutes);
        prediction.PreviousResult.ShouldNotBeNull();
        prediction.PreviousResult.Revision.ShouldBe(1);
        prediction.PreviousResult.P15Minutes.ShouldBe(first.P15Minutes);
        prediction.PreviousResult.P50Minutes.ShouldBe(first.P50Minutes);
        prediction.PreviousResult.P85Minutes.ShouldBe(first.P85Minutes);
        prediction.PreviousResult.RiskLevel.ShouldBe(first.Risk!.Level);
        prediction.PreviousResult.ExceedProbability.ShouldBe(first.Risk.ExceedProbability);
        prediction.PreviousResult.Source.ShouldBe(ForecastSource.Simple);

        var row = prediction.Analogs.Single(a => a.AnalogIssueId == excludedId);
        row.ExcludedByUser.ShouldBeTrue();
        row.ExclusionReason.ShouldBe(ExclusionReason.TooOld);
        row.Weight.ShouldBe(0.0);
        prediction.Analogs.Count.ShouldBe(second.Analogs.Count);
    }

    [Fact]
    public void Recalculate_NeverChangesTheMomentOfTheForecastNorTheParameters()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), NoExclusions(), Now);

        prediction.Recalculate(prediction.ToInput(), 5, OkResult(history), NoExclusions(), Now.AddHours(1));

        prediction.AsOf.ShouldBe(AsOf);
        prediction.Parameters.ShouldBe(Parameters);
        prediction.ParamsHash.ShouldBe(Parameters.Hash());
        prediction.ProjectId.ShouldBe(ProjectId);
        prediction.CreatedByUserId.ShouldBe(Author);
    }

    [Fact]
    public void Recalculate_ChangedDescription_Throws()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), NoExclusions(), Now);

        Should.Throw<DomainException>(() => prediction.Recalculate(prediction.ToInput() with { Title = "Another" }, 2, OkResult(history), NoExclusions(), Now));
        Should.Throw<DomainException>(() => prediction.Recalculate(prediction.ToInput() with { Complexity = 3 }, 2, OkResult(history), NoExclusions(), Now));
        Should.Throw<DomainException>(() => prediction.Recalculate(prediction.ToInput() with { Labels = ["other"] }, 2, OkResult(history), NoExclusions(), Now));
        prediction.Revision.ShouldBe(1);
    }

    [Fact]
    public void Recalculate_NoEstimate_ClearsTheEstimateAndTheRisk()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), NoExclusions(), Now);

        prediction.Recalculate(
            prediction.ToInput() with { UserEstimateMinutes = null },
            2,
            Engine.Run(Request("story", ["export"], ["excel"], 5, ["export", "report"]), Snapshot(history), Parameters),
            NoExclusions(),
            Now);

        prediction.UserEstimateMinutes.ShouldBeNull();
        prediction.RiskLevel.ShouldBeNull();
        prediction.RiskExceedProbability.ShouldBeNull();
        prediction.PreviousResult!.RiskLevel.ShouldNotBeNull();
    }

    [Fact]
    public void Recalculate_ToARefusal_ReplacesTheAnalogsByTheNearestIssues()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), NoExclusions(), Now);

        prediction.Recalculate(prediction.ToInput(), 2, AbstainedResult(history), NoExclusions(), Now);

        prediction.Status.ShouldBe(ForecastStatus.Abstained);
        prediction.P50Minutes.ShouldBeNull();
        prediction.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Nearest);
        prediction.PreviousResult!.P50Minutes.ShouldNotBeNull();
    }

    [Fact]
    public void Recalculate_FromARefusal_RemembersThatThereWereNoNumbers()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, AbstainedResult(history), NoExclusions(), Now);

        prediction.Recalculate(prediction.ToInput(), 2, OkResult(history), NoExclusions(), Now);

        prediction.PreviousResult!.P50Minutes.ShouldBeNull();
        prediction.PreviousResult.RiskLevel.ShouldBeNull();
        prediction.PreviousResult.Source.ShouldBeNull();
        prediction.Revision.ShouldBe(2);
    }

    [Fact]
    public void Recalculate_InvalidResult_ChangesNothing()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), NoExclusions(), Now);
        var p50 = prediction.P50Minutes;

        Should.Throw<DomainException>(() => prediction.Recalculate(prediction.ToInput(), 2, OkResult(history) with { P50Minutes = null }, NoExclusions(), Now));

        prediction.Revision.ShouldBe(1);
        prediction.P50Minutes.ShouldBe(p50);
        prediction.PreviousResult.ShouldBeNull();
    }

    [Fact]
    public void ToInput_ReturnsTheStoredInput()
    {
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()), NoExclusions(), Now);

        prediction.ToInput().ShouldBe(Input, new PredictionInputComparer());
    }

    // Records with lists compare the lists by reference: compare by content.
    private sealed class PredictionInputComparer : IEqualityComparer<PredictionInput>
    {
        public bool Equals(PredictionInput? x, PredictionInput? y)
            => x is not null && y is not null
               && x.Title == y.Title && x.Description == y.Description && x.IssueType == y.IssueType
               && x.Complexity == y.Complexity && x.UserEstimateMinutes == y.UserEstimateMinutes
               && x.Components.SequenceEqual(y.Components) && x.Labels.SequenceEqual(y.Labels);

        public int GetHashCode(PredictionInput obj) => obj.Title.GetHashCode(StringComparison.Ordinal);
    }
}
