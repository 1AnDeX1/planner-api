using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Predictions;

/// <summary>
/// Defect 43 (docs/open-questions.md), closed by plan 17a. The engine shows the closest active analogs and the excluded ones that would have been
/// among the closest of <b>all</b> candidates (<c>ClusterForecastEngine</c>, step 9), so an excluded analog below that cut has no row. The rows
/// are still only what is shown; the exclusion is no longer lost, because the state of the author's actions is stored with the forecast.
/// </summary>
[Trait("UC", "UC-03")]
public class LostExclusionRegressionTests
{
    private static readonly ForecastParameters Parameters = ForecastParameters.Default with { NCl = 1000, AnalogsShown = 3 };
    private static readonly PredictionInput Input = new("Export", null, "story", [], [], null);

    [Fact]
    public void AnExclusionBelowTheShownCut_HasNoRow_ButStaysInTheState_AndTheNextRevisionKeepsIt()
    {
        var history = Group(0, 12, 100, uniqueWord: true).ToList();
        Domain.Forecasting.Model.ForecastResult Calculate(params Guid[] excluded)
            => Run(Request(tokens: ["g0w0", "g0w1", "common"], excluded: excluded), history, Parameters);

        var prediction = Prediction.Create(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Input, Parameters, 1, AsOf, Calculate(), UserActions.None, AsOf);
        var first = prediction.Analogs.OrderBy(row => row.Rank).Select(row => row.AnalogIssueId).ToList();
        first.Count.ShouldBe(3);

        // Revision 2: the closest analog is excluded, and the fourth closest moves into the list.
        Recalculate(prediction, Calculate(first[0]), first[0]);
        var fourth = prediction.Analogs.Where(row => !first.Contains(row.AnalogIssueId)).ShouldHaveSingleItem().AnalogIssueId;

        // Revision 3: the user excludes that one too (it is on the screen).
        Recalculate(prediction, Calculate(first[0], fourth), first[0], fourth);

        prediction.AnalogCount.ShouldBe(10);
        prediction.SampleMinutes!.Count.ShouldBe(10);
        // The rows are what is shown: the second exclusion is below the cut ...
        prediction.Analogs.ShouldNotContain(row => row.AnalogIssueId == fourth);
        // ... and the state holds both.
        prediction.UserActions.Excluded.Select(item => item.IssueId).ShouldBe([first[0], fourth]);

        // Revision 4: calculated from the stored state, the analog stays out.
        var stored = prediction.UserActions.Excluded.Select(item => item.IssueId).ToArray();
        Recalculate(prediction, Calculate(stored), stored);

        prediction.AnalogCount.ShouldBe(10);
        prediction.UserActions.Excluded.Select(item => item.IssueId).ShouldBe([first[0], fourth]);
    }

    private static void Recalculate(Prediction prediction, Domain.Forecasting.Model.ForecastResult result, params Guid[] excluded)
        => prediction.Recalculate(
            Input,
            1,
            result,
            new UserActions(excluded.Select(id => new UserExclusion(id, null, null)), []),
            prediction.UpdatedAt.AddMinutes(1));
}
