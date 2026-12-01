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
    
    private static readonly ForecastParameters Parameters = ForecastParameters.Default with { NMin = 6 };

    private static readonly PredictionInput Input = new(
        "Export of reports to Excel", "Large projects", "story", ["export"], ["excel"], 300);

    private static List<HistoricalIssue> History(int count = 9)
        => [.. Enumerable.Range(0, count).Select(i => Issue(
            $"P-{i:000}",
            "story",
            ["export"],
            ["excel"],
            ["export", "report", $"w{i}"],
            daysBeforeAsOf: 2 + i,
            minutes: 200 + (i * 10),
            estimate: 180 + i))];

    private static ForecastRequest RequestFor(PredictionInput input, IEnumerable<Guid>? excluded = null, int? estimate = null)
        => Request(input.IssueType!, [.. input.Components], [.. input.Labels], ["export", "report"], estimate: estimate ?? input.UserEstimateMinutes, excluded: excluded);

    private static ForecastResult OkResult(List<HistoricalIssue> history, IEnumerable<Guid>? excluded = null, int? estimate = null)
        => Run(RequestFor(Input, excluded, estimate), history, Parameters);

    private static ForecastResult AbstainedResult(List<HistoricalIssue> history)
        => Run(RequestFor(Input), history, Parameters with { NMin = 500 });

    private static UserActions Excluding(Guid issueId, ExclusionReason reason, string? note = null)
        => new([new UserExclusion(issueId, reason, note)], []);

    [Trait("Req", "FR-18")]
    [Fact]
    public void Create_Ok_CopiesTheInputTheResultAndTheAnalogs()
    {
        var history = History();
        var result = OkResult(history);

        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 7, AsOf, result, UserActions.None, Now);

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
        prediction.UserEstimateMinutes.ShouldBe(300);

        prediction.Status.ShouldBe(ForecastStatus.Ok);
        prediction.AbstainReason.ShouldBeNull();
        prediction.P15Minutes.ShouldBe(result.P15Minutes);
        prediction.P50Minutes.ShouldBe(result.P50Minutes);
        prediction.P85Minutes.ShouldBe(result.P85Minutes);
        prediction.Source.ShouldBe(ForecastSource.Cluster);
        prediction.Confidence.ShouldBe(result.Confidence);
        prediction.ClusterSize.ShouldBe(9);
        prediction.ClusterMerged.ShouldBe(false);
        prediction.ClusterSimilarity.ShouldBe(result.Cluster!.Similarity);
        prediction.TextModeUsed.ShouldBe(TextMode.Words);
        prediction.TextFallback.ShouldBeNull();
        prediction.Concepts.ShouldBeNull();
        prediction.RiskLevel.ShouldBe(result.Risk!.Level);
        prediction.RiskExceedProbability.ShouldBe(result.Risk.ExceedProbability);
        prediction.AnalogCount.ShouldBe(9);
        prediction.Engine.ShouldBe("cluster");
        prediction.ModelVersion.ShouldBe("cluster-1.0");
        prediction.IndexVersion.ShouldBe(7);

        prediction.Parameters.ShouldBe(Parameters);
        prediction.ParamsHash.ShouldBe(Parameters.Hash());

        prediction.Analogs.Count.ShouldBe(9);
        prediction.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Analog && a.PredictionId == prediction.Id);
        var first = prediction.Analogs.OrderBy(a => a.Rank).First();
        var source = history.Single(h => h.Id == first.AnalogIssueId);
        first.TargetMinutes.ShouldBe(source.TargetMinutes);
        first.OriginalEstimateMinutes.ShouldBe(source.OriginalEstimateMinutes);
        first.CompletedAt.ShouldBe(source.CompletedAt);
        first.Similarity.ShouldBe(result.Analogs[0].Similarity);
        first.WhySimilar.ShouldBe(result.Analogs[0].WhySimilar);
        prediction.LinkedExternalKey.ShouldBeNull();
        prediction.ActualEffortMinutes.ShouldBeNull();
    }

    [Fact]
    public void Create_Ok_KeepsExcludedAnalogsWithTheirReasonAndNote()
    {
        var history = History();
        var firstId = OkResult(history).Analogs[0].IssueId;
        var result = OkResult(history, excluded: [firstId]);
        var actions = Excluding(firstId, ExclusionReason.Anomaly, "one-off migration");

        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, result, actions, Now);

        var excluded = prediction.Analogs.Single(a => a.AnalogIssueId == firstId);
        excluded.ExcludedByUser.ShouldBeTrue();
        excluded.ExclusionReason.ShouldBe(ExclusionReason.Anomaly);
        excluded.ExclusionNote.ShouldBe("one-off migration");
        prediction.Analogs.Where(a => a.AnalogIssueId != firstId).ShouldAllBe(a => !a.ExcludedByUser && a.ExclusionReason == null && a.ExclusionNote == null);
    }

    [Fact]
    public void Create_Abstained_KeepsTheNearestIssuesAsNearestRows()
    {
        var result = AbstainedResult(History());

        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, result, UserActions.None, Now);

        prediction.Status.ShouldBe(ForecastStatus.Abstained);
        prediction.AbstainReason.ShouldBe(AbstainReason.TooFewIssues);
        prediction.P15Minutes.ShouldBeNull();
        prediction.P50Minutes.ShouldBeNull();
        prediction.P85Minutes.ShouldBeNull();
        prediction.Source.ShouldBeNull();
        prediction.Confidence.ShouldBeNull();
        prediction.RiskLevel.ShouldBeNull();
        prediction.RiskExceedProbability.ShouldBeNull();
        prediction.AnalogCount.ShouldBe(result.AnalogCount);
        prediction.ClusterSize.ShouldBeNull();
        prediction.ClusterSimilarity.ShouldBeNull();
        prediction.ClusterMerged.ShouldBeNull();

        prediction.Analogs.Count.ShouldBe(5);
        prediction.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Nearest && !a.ExcludedByUser && !a.AddedManually);
        prediction.Analogs.ShouldAllBe(a => a.WhySimilar == null);
        prediction.Analogs.Select(a => a.Rank).Order().ShouldBe([1, 2, 3, 4, 5]);
    }

    [Fact]
    public void Create_ParameterSnapshot_IsTheParametersGivenNotAReference()
    {
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()), UserActions.None, Now);

        // The stored hash is the hash of the stored parameters, which is what makes the record reproducible.
        prediction.Parameters.Hash().ShouldBe(prediction.ParamsHash);
        prediction.ParamsHash.ShouldNotBe(ForecastParameters.Default.Hash());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Create_NonPositiveEstimate_Throws(int estimate)
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input with { UserEstimateMinutes = estimate }, Parameters, 1, AsOf, OkResult(History()), UserActions.None, Now));

    [Fact]
    public void Create_BlankTitle_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input with { Title = "  " }, Parameters, 1, AsOf, OkResult(History()), UserActions.None, Now));

    [Fact]
    public void Create_EmptyIds_Throw()
    {
        var result = OkResult(History());

        Should.Throw<DomainException>(() => Prediction.Create(Guid.Empty, Author, Input, Parameters, 1, AsOf, result, UserActions.None, Now));
        Should.Throw<DomainException>(() => Prediction.Create(ProjectId, Guid.Empty, Input, Parameters, 1, AsOf, result, UserActions.None, Now));
    }

    [Fact]
    public void Create_OkWithoutMedian_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()) with { P50Minutes = null }, UserActions.None, Now));

    [Fact]
    public void Create_AbstainedWithMedian_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, AbstainedResult(History()) with { P50Minutes = 100, P15Minutes = 90, P85Minutes = 110 }, UserActions.None, Now));

    [Fact]
    public void Create_AbstainedWithoutReason_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, AbstainedResult(History()) with { AbstainReason = null }, UserActions.None, Now));

    [Fact]
    public void Create_OkWithAReason_Throws()
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()) with { AbstainReason = AbstainReason.NoHistory }, UserActions.None, Now));

    [Fact]
    public void Create_DecreasingPercentiles_Throw()
    {
        var result = OkResult(History());

        Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, result with { P15Minutes = result.P50Minutes + 1 }, UserActions.None, Now));
        Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf, result with { P85Minutes = result.P50Minutes - 1 }, UserActions.None, Now));
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    public void Create_RiskProbabilityOutsideZeroToOne_Throws(double probability)
        => Should.Throw<DomainException>(() => Prediction.Create(
            ProjectId, Author, Input, Parameters, 1, AsOf,
            OkResult(History()) with { Risk = new RiskAssessment(probability, RiskLevel.High) }, UserActions.None, Now));

    [Fact]
    public void Recalculate_RaisesTheRevision_KeepsThePreviousNumbers_AndSwapsTheAnalogs()
    {
        var history = History();
        var first = OkResult(history);
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, first, UserActions.None, Now);
        var excludedId = first.Analogs[0].IssueId;
        var second = OkResult(history, excluded: [excludedId], estimate: 240);
        var later = Now.AddMinutes(5);

        prediction.Recalculate(
            prediction.ToInput() with { UserEstimateMinutes = 240 },
            indexVersion: 2,
            second,
            Excluding(excludedId, ExclusionReason.TooOld),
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
        prediction.PreviousResult.Source.ShouldBe(ForecastSource.Cluster);

        var row = prediction.Analogs.Single(a => a.AnalogIssueId == excludedId);
        row.ExcludedByUser.ShouldBeTrue();
        row.ExclusionReason.ShouldBe(ExclusionReason.TooOld);
        prediction.Analogs.Count.ShouldBe(second.Analogs.Count);
    }

    [Fact]
    public void Recalculate_NeverChangesTheMomentOfTheForecastNorTheParameters()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), UserActions.None, Now);

        prediction.Recalculate(prediction.ToInput(), 5, OkResult(history), UserActions.None, Now.AddHours(1));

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
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), UserActions.None, Now);

        Should.Throw<DomainException>(() => prediction.Recalculate(prediction.ToInput() with { Title = "Another" }, 2, OkResult(history), UserActions.None, Now));
        Should.Throw<DomainException>(() => prediction.Recalculate(prediction.ToInput() with { Labels = ["other"] }, 2, OkResult(history), UserActions.None, Now));
        prediction.Revision.ShouldBe(1);
    }

    [Fact]
    public void Recalculate_NoEstimate_ClearsTheEstimateAndTheRisk()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), UserActions.None, Now);

        prediction.Recalculate(
            prediction.ToInput() with { UserEstimateMinutes = null },
            2,
            Run(Request("story", ["export"], ["excel"], ["export", "report"]), history, Parameters),
            UserActions.None,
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
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), UserActions.None, Now);

        prediction.Recalculate(prediction.ToInput(), 2, AbstainedResult(history), UserActions.None, Now);

        prediction.Status.ShouldBe(ForecastStatus.Abstained);
        prediction.P50Minutes.ShouldBeNull();
        prediction.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Nearest);
        prediction.PreviousResult!.P50Minutes.ShouldNotBeNull();
    }

    [Fact]
    public void Recalculate_FromARefusal_RemembersThatThereWereNoNumbers()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, AbstainedResult(history), UserActions.None, Now);

        prediction.Recalculate(prediction.ToInput(), 2, OkResult(history), UserActions.None, Now);

        prediction.PreviousResult!.P50Minutes.ShouldBeNull();
        prediction.PreviousResult.RiskLevel.ShouldBeNull();
        prediction.PreviousResult.Source.ShouldBeNull();
        prediction.Revision.ShouldBe(2);
    }

    [Fact]
    public void Recalculate_InvalidResult_ChangesNothing()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), UserActions.None, Now);
        var p50 = prediction.P50Minutes;

        Should.Throw<DomainException>(() => prediction.Recalculate(prediction.ToInput(), 2, OkResult(history) with { P50Minutes = null }, UserActions.None, Now));

        prediction.Revision.ShouldBe(1);
        prediction.P50Minutes.ShouldBe(p50);
        prediction.PreviousResult.ShouldBeNull();
    }

    // ---- the actions of the author are state of the forecast (plan 17a) -------------------------------------------------

    [Fact]
    public void Create_WithoutActions_HasNone()
    {
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()), UserActions.None, Now);

        prediction.UserActions.Excluded.ShouldBeEmpty();
        prediction.UserActions.Forced.ShouldBeEmpty();
    }

    [Fact]
    public void Recalculate_ToARefusal_KeepsTheActions_AlthoughNoRowHoldsThem()
    {
        var history = History();
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), UserActions.None, Now);
        var actions = new UserActions([new UserExclusion(history[0].Id, ExclusionReason.Other, "mine")], [history[1].Id]);

        prediction.Recalculate(prediction.ToInput(), 2, AbstainedResult(history), actions, Now);

        prediction.UserActions.ShouldBe(actions);
        prediction.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Nearest && !a.ExcludedByUser && !a.AddedManually);
    }

    [Fact]
    public void Recalculate_InvalidResult_KeepsTheStoredActions()
    {
        var history = History();
        var actions = Excluding(history[0].Id, ExclusionReason.Anomaly);
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(history), actions, Now);

        Should.Throw<DomainException>(
            () => prediction.Recalculate(prediction.ToInput(), 2, OkResult(history) with { P50Minutes = null }, UserActions.None, Now));

        prediction.UserActions.ShouldBe(actions);
    }

    [Fact]
    public void UserActions_AreEqualByValue_TheListsKeptApart()
    {
        var id = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var actions = new UserActions([new UserExclusion(id, ExclusionReason.TooOld, "n")], [other]);

        actions.ShouldBe(new UserActions([new UserExclusion(id, ExclusionReason.TooOld, "n")], [other]));
        actions.GetHashCode().ShouldBe(new UserActions([new UserExclusion(id, ExclusionReason.TooOld, "n")], [other]).GetHashCode());
        actions.ShouldNotBe(new UserActions([new UserExclusion(id, ExclusionReason.TooOld, "another")], [other]));
        actions.ShouldNotBe(new UserActions([new UserExclusion(id, null, "n")], [other]));
        actions.ShouldNotBe(new UserActions([], [id, other]));
        new UserActions([], []).ShouldBe(UserActions.None);
    }

    [Fact]
    public void UserActions_AnIssueTwiceInOneList_Throws_ButMayBeInBoth()
    {
        var id = Guid.CreateVersion7();

        Should.Throw<DomainException>(() => new UserActions([new UserExclusion(id, null, null), new UserExclusion(id, null, "again")], []));
        Should.Throw<DomainException>(() => new UserActions([], [id, id]));
        new UserActions([new UserExclusion(id, null, null)], [id]).Forced.ShouldBe([id]);
    }

    [Theory]
    [InlineData(null, "stored", "stored")]
    [InlineData(null, null, null)]
    [InlineData("new", "stored", "new")]
    [InlineData("new", null, "new")]
    [InlineData("", "stored", null)]
    [InlineData("", null, null)]
    [InlineData(" ", "stored", " ")]
    public void UserExclusion_NoteAfter_KeepsReplacesOrRemovesTheStoredNote(string? sent, string? stored, string? expected)
        => UserExclusion.NoteAfter(sent, stored).ShouldBe(expected);

    [Fact]
    public void UserExclusion_AsText_NeverShowsTheNote()
        => new UserExclusion(Guid.CreateVersion7(), ExclusionReason.Other, "a private note").ToString().ShouldNotContain("private");

    [Fact]
    public void ToInput_ReturnsTheStoredInput()
    {
        var prediction = Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, OkResult(History()), UserActions.None, Now);

        prediction.ToInput().ShouldBe(Input, new PredictionInputComparer());
    }

    // Records with lists compare the lists by reference: compare by content.
    private sealed class PredictionInputComparer : IEqualityComparer<PredictionInput>
    {
        public bool Equals(PredictionInput? x, PredictionInput? y)
            => x is not null && y is not null
               && x.Title == y.Title && x.Description == y.Description && x.IssueType == y.IssueType
               && x.UserEstimateMinutes == y.UserEstimateMinutes
               && x.Components.SequenceEqual(y.Components) && x.Labels.SequenceEqual(y.Labels);

        public int GetHashCode(PredictionInput obj) => obj.Title.GetHashCode(StringComparison.Ordinal);
    }
}
