using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>
/// Plan 14, stage C: the text of a forecast is compared by its words or by the concepts a language model extracts. The model and the new
/// issue are always in the same space; when the concepts cannot be had the whole forecast falls back to words and says why. No network: the
/// service is a fake that answers what the test says.
/// </summary>
[Trait("UC", "UC-02")]
public class ForecastTextModeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ForecastWorld WorldWith(TextMode mode, int issuesWithConcepts = 30, bool keyConfigured = true)
    {
        var world = new ForecastWorld(historySize: 30);
        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, TextMode = mode }, world.World.Time.GetUtcNow());
        world.SetHistory(world.History.Snapshot.Issues.Select((issue, index) => index < issuesWithConcepts ? issue with { Concepts = ["export", "report"] } : issue));
        world.Extractor.IsConfigured = keyConfigured;
        return world;
    }

    private static async Task<ForecastDto> CreateAsync(ForecastWorld world)
    {
        var result = await world.Create().HandleAsync(ForecastWorld.NewForecast(world.Project.Id), Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    [Fact]
    public async Task Words_NeverTouchTheService()
    {
        var world = WorldWith(TextMode.Words);

        var forecast = await CreateAsync(world);

        world.Extractor.Calls.ShouldBe(0);
        world.Models.ModesAsked.ShouldBe([TextMode.Words]);
        forecast.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Words, TextMode.Words, null));
        world.Predictions.Items.Single().Concepts.ShouldBeNull();
    }

    [Fact]
    public async Task Claude_WithAllTheConcepts_BuildsFromConcepts_AndKeepsTheConceptsOfTheNewIssue()
    {
        var world = WorldWith(TextMode.Claude);
        world.Extractor.Answer = tasks => new ConceptExtraction(tasks.ToDictionary(t => t.Id, t => (IReadOnlyList<string>)["export", "excel"]), null);

        var forecast = await CreateAsync(world);

        forecast.Status.ShouldBe(ForecastStatus.Ok);
        forecast.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Claude, TextMode.Claude, null));
        world.Extractor.Calls.ShouldBe(1);
        world.Extractor.Asked.Single().Single().Title.ShouldContain("Export reports");
        world.Engine.LastModel!.TextModeUsed.ShouldBe(TextMode.Claude);
        world.Engine.LastRequest!.Concepts.ShouldBe(["export", "excel"]);
        world.Predictions.Items.Single().Concepts.ShouldBe(["export", "excel"]);
    }

    [Fact]
    public async Task Claude_WithoutAKey_FallsBackToWords_WithoutAsking()
    {
        var world = WorldWith(TextMode.Claude, keyConfigured: false);

        var forecast = await CreateAsync(world);

        forecast.Status.ShouldBe(ForecastStatus.Ok);
        forecast.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Claude, TextMode.Words, TextFallbackReason.NoKey));
        world.Extractor.Calls.ShouldBe(0);
        world.Engine.LastModel!.TextModeUsed.ShouldBe(TextMode.Words);
        world.Engine.LastRequest!.Concepts.ShouldBeNull();
    }

    [Fact]
    public async Task Claude_WithFewerThanNinetyFivePercent_FallsBackToWords_AsIndexIncomplete_WithoutAsking()
    {
        var world = WorldWith(TextMode.Claude, issuesWithConcepts: 28); // 93 %

        var forecast = await CreateAsync(world);

        forecast.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Claude, TextMode.Words, TextFallbackReason.IndexIncomplete));
        world.Extractor.Calls.ShouldBe(0, "no concepts are needed when the model cannot use them");
        world.Predictions.Items.Single().TextFallback.ShouldBe(TextFallbackReason.IndexIncomplete);
    }

    [Fact]
    public async Task Claude_ExactlyNinetyFivePercent_IsEnough()
    {
        var world = WorldWith(TextMode.Claude, issuesWithConcepts: 29); // 29 of 30 is 96.7 %; 19 of 20 would be exactly 95 %

        var forecast = await CreateAsync(world);

        forecast.TextMode!.Used.ShouldBe(TextMode.Claude);
    }

    [Theory]
    [InlineData(ConceptFailure.Unavailable, TextFallbackReason.ApiUnavailable)]
    [InlineData(ConceptFailure.InvalidResponse, TextFallbackReason.InvalidResponse)]
    [InlineData(ConceptFailure.NoKey, TextFallbackReason.NoKey)]
    public async Task Claude_WhenTheServiceFails_TheForecastIsMadeByWords_WithTheReason(ConceptFailure failure, TextFallbackReason reason)
    {
        var world = WorldWith(TextMode.Claude);
        world.Extractor.Answer = _ => ConceptExtraction.Failed(failure);

        var forecast = await CreateAsync(world);

        forecast.Status.ShouldBe(ForecastStatus.Ok);
        forecast.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Claude, TextMode.Words, reason));
        world.Models.ModesAsked.ShouldBe([TextMode.Claude, TextMode.Words], "the model of concepts was looked at, then the model of words");
        world.Engine.LastModel!.TextModeUsed.ShouldBe(TextMode.Words);
        world.Engine.LastRequest!.Concepts.ShouldBeNull("the spaces are never mixed");
    }

    [Fact]
    public async Task Claude_AnAnswerWithoutTheTask_IsAnInvalidResponse()
    {
        var world = WorldWith(TextMode.Claude);
        world.Extractor.Answer = _ => new ConceptExtraction(new Dictionary<string, IReadOnlyList<string>>(), null);

        var forecast = await CreateAsync(world);

        forecast.TextMode!.FallbackReason.ShouldBe(TextFallbackReason.InvalidResponse);
    }

    [Fact]
    public async Task Claude_AnAnswerWithNoConcepts_IsAnInvalidResponse()
    {
        var world = WorldWith(TextMode.Claude);
        world.Extractor.Answer = tasks => new ConceptExtraction(tasks.ToDictionary(t => t.Id, _ => (IReadOnlyList<string>)[]), null);

        var forecast = await CreateAsync(world);

        forecast.TextMode!.FallbackReason.ShouldBe(TextFallbackReason.InvalidResponse);
    }

    [Fact]
    public async Task Recalculate_UsesTheStoredConcepts_AndDoesNotAskAgain()
    {
        var world = WorldWith(TextMode.Claude);
        var created = await CreateAsync(world);
        world.Extractor.Calls.ShouldBe(1);

        var result = await world.Recalculate().HandleAsync(
            new RecalculateForecastCommand(
                world.Project.Id,
                created.Id,
                Excluded: Optional.Of<IReadOnlyList<ExcludedAnalogInput>?>([new ExcludedAnalogInput(created.Analogs[0].IssueId, "anomaly", null)]),
                UserEstimateMinutes: Optional.Of<int?>(240)),
            Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        world.Extractor.Calls.ShouldBe(1, "the concepts of the new issue are stored with the forecast");
        world.Engine.LastRequest!.Concepts.ShouldBe(["export", "report"]);
        result.Value.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Claude, TextMode.Claude, null));
        world.Predictions.Items.Single().Concepts.ShouldBe(["export", "report"]);
    }

    [Fact]
    public async Task Recalculate_AfterAFailure_DoesNotTryTheServiceAgain_AndKeepsTheReason()
    {
        var world = WorldWith(TextMode.Claude);
        world.Extractor.Answer = _ => ConceptExtraction.Failed(ConceptFailure.Unavailable);
        var created = await CreateAsync(world);
        world.Extractor.Calls.ShouldBe(1);

        // The service is fine now, but a recalculation does not repeat the first attempt behind the user's back.
        world.Extractor.Answer = tasks => new ConceptExtraction(tasks.ToDictionary(t => t.Id, t => (IReadOnlyList<string>)["export"]), null);
        var result = await world.Recalculate().HandleAsync(new RecalculateForecastCommand(world.Project.Id, created.Id, UserEstimateMinutes: Optional.Of<int?>(300)), Ct);

        world.Extractor.Calls.ShouldBe(1);
        result.Value.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Claude, TextMode.Words, TextFallbackReason.ApiUnavailable));
    }

    [Fact]
    public async Task Recalculate_TheProjectsModeChangedAfterwards_DoesNotMatter_TheForecastKeepsItsOwn()
    {
        var world = WorldWith(TextMode.Words);
        var created = await CreateAsync(world);

        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, TextMode = TextMode.Claude }, world.World.Time.GetUtcNow());
        var result = await world.Recalculate().HandleAsync(new RecalculateForecastCommand(world.Project.Id, created.Id, UserEstimateMinutes: Optional.Of<int?>(300)), Ct);

        world.Extractor.Calls.ShouldBe(0);
        result.Value.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Words, TextMode.Words, null));
    }
}
