using Planner.Domain.Common;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Predictions;

/// <summary>Plan 10: linking a forecast to an issue, the actual time and what is computed from it.</summary>
public class PredictionFeedbackTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 9, 30, 0, TimeSpan.FromHours(2));
    private static readonly DateTimeOffset Later = Now.AddDays(3);
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly Guid Author = Guid.CreateVersion7();
    private static readonly SimpleForecastEngine Engine = new(SimpleEngineSettings.Default);
    private static readonly ForecastParameters Parameters = ForecastParameters.Default with { NMin = 5 };

    private static readonly PredictionInput Input = new(
        "Export of reports to Excel", "Large projects", "story", ["export"], ["excel"], 5, 300);

    private static List<HistoricalIssue> History(int count = 25)
        => [.. Enumerable.Range(0, count).Select(i => Issue(
            $"P-{i:000}", "story", ["export"], ["excel"], 5, ["export", "report", $"w{i}"], daysBeforeAsOf: 2 + i, activeMinutes: 200 + (i * 10), estimate: 180 + i))];

    private static Prediction OkPrediction(int? estimate = 300)
    {
        var request = Request("story", ["export"], ["excel"], 5, ["export", "report"], estimate);
        var result = Engine.Run(request, Snapshot(History()), Parameters);
        result.Status.ShouldBe(ForecastStatus.Ok);
        return Prediction.Create(ProjectId, Author, Input with { UserEstimateMinutes = estimate }, Parameters, 1, AsOf, result, new Dictionary<Guid, ExclusionInfo>(), Now);
    }

    private static Prediction AbstainedPrediction()
    {
        var request = Request("story", ["export"], ["excel"], 5, ["export", "report"], 300);
        var result = Engine.Run(request, Snapshot(History()), Parameters with { NMin = 500 });
        result.Status.ShouldBe(ForecastStatus.Abstained);
        return Prediction.Create(ProjectId, Author, Input, Parameters, 1, AsOf, result, new Dictionary<Guid, ExclusionInfo>(), Now);
    }

    // ---- Linking ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void New_Forecast_HasNoLinkNoFactAndNothingComputedFromThem()
    {
        var prediction = OkPrediction();

        prediction.LinkedExternalKey.ShouldBeNull();
        prediction.LinkedIssueId.ShouldBeNull();
        prediction.ActualActiveMinutes.ShouldBeNull();
        prediction.ActualFilledAt.ShouldBeNull();
        prediction.WithinRange.ShouldBeNull();
        prediction.ActualToP50.ShouldBeNull();
        prediction.ActualToUserEstimate.ShouldBeNull();
    }

    [Fact]
    public void LinkTo_SetsKeyAndIssue_TouchesUpdatedAt_AndLeavesTheNumbersAlone()
    {
        var prediction = OkPrediction();
        var before = (prediction.P15Minutes, prediction.P50Minutes, prediction.P85Minutes, prediction.Revision, prediction.Analogs.Count);
        var issueId = Guid.CreateVersion7();

        prediction.LinkTo("DEMO-716", issueId, Later);

        prediction.LinkedExternalKey.ShouldBe("DEMO-716");
        prediction.LinkedIssueId.ShouldBe(issueId);
        prediction.UpdatedAt.ShouldBe(Later.ToUniversalTime());
        (prediction.P15Minutes, prediction.P50Minutes, prediction.P85Minutes, prediction.Revision, prediction.Analogs.Count).ShouldBe(before);
    }

    [Fact]
    public void LinkTo_WithoutAnImportedIssue_KeepsOnlyTheKey()
    {
        var prediction = OkPrediction();

        prediction.LinkTo("DEMO-716", null, Later);

        prediction.LinkedExternalKey.ShouldBe("DEMO-716");
        prediction.LinkedIssueId.ShouldBeNull();
    }

    [Fact]
    public void LinkTo_Again_ReplacesTheLink_WhileThereIsNoFact()
    {
        var prediction = OkPrediction();
        prediction.LinkTo("DEMO-1", Guid.CreateVersion7(), Later);

        prediction.LinkTo("DEMO-2", null, Later.AddHours(1));

        prediction.LinkedExternalKey.ShouldBe("DEMO-2");
        prediction.LinkedIssueId.ShouldBeNull();
    }

    [Fact]
    public void LinkTo_AfterTheFact_Throws_AndKeepsTheOldLink()
    {
        var prediction = OkPrediction();
        var issueId = Guid.CreateVersion7();
        prediction.LinkTo("DEMO-1", issueId, Later);
        prediction.ApplyActual(300, Later);

        Should.Throw<DomainException>(() => prediction.LinkTo("DEMO-2", null, Later.AddHours(1)));

        prediction.LinkedExternalKey.ShouldBe("DEMO-1");
        prediction.LinkedIssueId.ShouldBe(issueId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void LinkTo_EmptyKey_Throws(string key)
        => Should.Throw<DomainException>(() => OkPrediction().LinkTo(key, null, Later));

    [Fact]
    public void LinkTo_EmptyIssueId_Throws()
        => Should.Throw<DomainException>(() => OkPrediction().LinkTo("DEMO-1", Guid.Empty, Later));

    [Fact]
    public void Unlink_ClearsKeyAndIssue()
    {
        var prediction = OkPrediction();
        prediction.LinkTo("DEMO-1", Guid.CreateVersion7(), Later);

        prediction.Unlink(Later.AddHours(1));

        prediction.LinkedExternalKey.ShouldBeNull();
        prediction.LinkedIssueId.ShouldBeNull();
        prediction.UpdatedAt.ShouldBe(Later.AddHours(1).ToUniversalTime());
    }

    [Fact]
    public void Unlink_NotLinked_ChangesNothing()
    {
        var prediction = OkPrediction();
        var updated = prediction.UpdatedAt;

        prediction.Unlink(Later);

        prediction.UpdatedAt.ShouldBe(updated);
    }

    [Fact]
    public void Unlink_AfterTheFact_Throws()
    {
        var prediction = OkPrediction();
        prediction.LinkTo("DEMO-1", null, Later);
        prediction.ApplyActual(300, Later);

        Should.Throw<DomainException>(() => prediction.Unlink(Later));

        prediction.LinkedExternalKey.ShouldBe("DEMO-1");
    }

    // ---- The fact ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void ApplyActual_WithoutALink_Throws()
    {
        var prediction = OkPrediction();

        Should.Throw<DomainException>(() => prediction.ApplyActual(300, Later));

        prediction.ActualActiveMinutes.ShouldBeNull();
    }

    [Fact]
    public void ApplyActual_NegativeMinutes_Throws()
    {
        var prediction = OkPrediction();
        prediction.LinkTo("DEMO-1", null, Later);

        Should.Throw<DomainException>(() => prediction.ApplyActual(-1, Later));
    }

    [Fact]
    public void ApplyActual_StoresMinutesAndWhen_AndAChangedValueReplacesIt()
    {
        var prediction = OkPrediction();
        prediction.LinkTo("DEMO-1", null, Later);

        prediction.ApplyActual(410, Later);
        prediction.ActualActiveMinutes.ShouldBe(410);
        prediction.ActualFilledAt.ShouldBe(Later.ToUniversalTime());

        prediction.ApplyActual(380, Later.AddDays(1));
        prediction.ActualActiveMinutes.ShouldBe(380);
        prediction.ActualFilledAt.ShouldBe(Later.AddDays(1).ToUniversalTime());
    }

    [Fact]
    public void ClearActual_TakesTheFactBack_AndKeepsTheLink()
    {
        var prediction = OkPrediction();
        prediction.LinkTo("DEMO-1", null, Later);
        prediction.ApplyActual(410, Later);

        prediction.ClearActual();

        prediction.ActualActiveMinutes.ShouldBeNull();
        prediction.ActualFilledAt.ShouldBeNull();
        prediction.LinkedExternalKey.ShouldBe("DEMO-1");
        prediction.WithinRange.ShouldBeNull();
    }

    [Fact]
    public void ClearActual_AfterwardsTheForecastCanBeLinkedAgain()
    {
        var prediction = OkPrediction();
        prediction.LinkTo("DEMO-1", null, Later);
        prediction.ApplyActual(410, Later);
        prediction.ClearActual();

        prediction.LinkTo("DEMO-2", null, Later.AddDays(1));

        prediction.LinkedExternalKey.ShouldBe("DEMO-2");
    }

    // ---- What is computed from the fact -----------------------------------------------------------------------------------

    [Fact]
    public void Ratios_AreActualOverMedianAndActualOverTheUsersEstimate()
    {
        var prediction = OkPrediction(estimate: 300);
        prediction.LinkTo("DEMO-1", null, Later);
        prediction.ApplyActual(410, Later);

        prediction.ActualToP50!.Value.ShouldBe(410.0 / prediction.P50Minutes!.Value, 1e-12);
        prediction.ActualToUserEstimate!.Value.ShouldBe(410.0 / 300.0, 1e-12);
    }

    [Fact]
    public void ActualToUserEstimate_WithoutAnEstimate_IsNull_ButTheOtherRatioIsNot()
    {
        var prediction = OkPrediction(estimate: null);
        prediction.LinkTo("DEMO-1", null, Later);
        prediction.ApplyActual(410, Later);

        prediction.ActualToUserEstimate.ShouldBeNull();
        prediction.ActualToP50.ShouldNotBeNull();
        prediction.WithinRange.ShouldNotBeNull();
    }

    [Fact]
    public void WithinRange_EndsOfTheRangeAreInside_JustOutsideIsNot()
    {
        var prediction = OkPrediction();
        var p15 = prediction.P15Minutes!.Value;
        var p85 = prediction.P85Minutes!.Value;
        prediction.LinkTo("DEMO-1", null, Later);

        prediction.ApplyActual(p15, Later);
        prediction.WithinRange.ShouldBe(true);
        prediction.ApplyActual(p85, Later);
        prediction.WithinRange.ShouldBe(true);
        prediction.ApplyActual(p15 - 1, Later);
        prediction.WithinRange.ShouldBe(false);
        prediction.ApplyActual(p85 + 1, Later);
        prediction.WithinRange.ShouldBe(false);
    }

    [Fact]
    public void Refusal_HasAFactButNoRangeAndNoRatioToTheMedian()
    {
        var prediction = AbstainedPrediction();
        prediction.LinkTo("DEMO-1", null, Later);
        prediction.ApplyActual(410, Later);

        prediction.ActualActiveMinutes.ShouldBe(410);
        prediction.WithinRange.ShouldBeNull();
        prediction.ActualToP50.ShouldBeNull();
        prediction.ActualToUserEstimate!.Value.ShouldBe(410.0 / 300.0, 1e-12);
    }

    [Theory]
    [InlineData(ForecastStatus.Ok, 100, 300, 100, true)]
    [InlineData(ForecastStatus.Ok, 100, 300, 300, true)]
    [InlineData(ForecastStatus.Ok, 100, 300, 99, false)]
    [InlineData(ForecastStatus.Ok, 100, 300, 301, false)]
    [InlineData(ForecastStatus.Ok, 100, 300, null, null)]
    [InlineData(ForecastStatus.Ok, null, 300, 150, null)]
    [InlineData(ForecastStatus.Abstained, 100, 300, 150, null)]
    public void IsWithinRange_IsTheOneRuleForRowsToo(ForecastStatus status, int? p15, int? p85, int? actual, bool? expected)
        => Prediction.IsWithinRange(status, p15, p85, actual).ShouldBe(expected);

    [Fact]
    public void Recalculating_AfterLinking_KeepsTheLinkAndTheFact()
    {
        var prediction = OkPrediction();
        prediction.LinkTo("DEMO-1", Guid.CreateVersion7(), Later);
        prediction.ApplyActual(410, Later);
        var request = Request("story", ["export"], ["excel"], 5, ["export", "report"], 250);
        var result = Engine.Run(request, Snapshot(History()), Parameters);

        prediction.Recalculate(Input with { UserEstimateMinutes = 250 }, 2, result, new Dictionary<Guid, ExclusionInfo>(), Later.AddDays(1));

        prediction.LinkedExternalKey.ShouldBe("DEMO-1");
        prediction.ActualActiveMinutes.ShouldBe(410);
        prediction.ActualToUserEstimate!.Value.ShouldBe(410.0 / 250.0, 1e-12);
    }
}
