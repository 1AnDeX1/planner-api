using Planner.Application.Common;
using Planner.Application.Features.Analytics;
using Planner.Application.Features.Forecasts;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 20: the switch "I am confident in the task" through the use cases, and the backtest of a variant.</summary>
[Trait("Plan", "20")]
[Trait("UC", "UC-02")]
public class ForecastVariantTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The same issues with other times as the final variant: what a forecast is made of shows which history it read.
    private static ForecastWorld WorldWithTwoHistories()
    {
        var world = new ForecastWorld();
        world.History.FinalSnapshot = new HistorySnapshot(
            world.Project.Id,
            1,
            [.. ForecastWorld.MakeHistory(30).Select(issue => issue with { TargetMinutes = issue.TargetMinutes * 10 })],
            FeatureVariant.Final);
        return world;
    }

    private static async Task<ForecastDto> CreateAsync(ForecastWorld world, bool confident)
    {
        var command = ForecastWorld.NewForecast(world.Project.Id) with { ConfidentInTask = confident };
        var result = await world.Create().HandleAsync(command, Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    [Fact]
    public async Task Create_ByDefault_ReadsTheHistoryAtCreation_AndKeepsThatVariant()
    {
        var world = WorldWithTwoHistories();

        var result = await world.Create().HandleAsync(ForecastWorld.NewForecast(world.Project.Id), Ct);

        world.History.Variants.ShouldBe([FeatureVariant.Creation]);
        result.Value.ConfidentInTask.ShouldBeFalse();
        var stored = world.Predictions.Items.Single();
        stored.FeatureVariant.ShouldBe(FeatureVariant.Creation);
        stored.ParamsHash.ShouldBe(stored.Parameters.Hash());
    }

    [Fact]
    public async Task Create_WhenConfident_ReadsTheFinalHistory_AndKeepsTheVariantInTheForecast()
    {
        var world = WorldWithTwoHistories();

        var raw = await CreateAsync(world, confident: false);
        var confident = await CreateAsync(world, confident: true);

        world.History.Variants.ShouldBe([FeatureVariant.Creation, FeatureVariant.Final]);
        confident.ConfidentInTask.ShouldBeTrue();
        confident.P50Minutes!.Value.ShouldBe(raw.P50Minutes!.Value * 10);
        var stored = world.Predictions.Items.Last();
        stored.FeatureVariant.ShouldBe(FeatureVariant.Final);
        stored.ParamsHash.ShouldBe(stored.Parameters.Hash(FeatureVariant.Final));
        stored.ParamsHash.ShouldNotBe(world.Predictions.Items.First().ParamsHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recalculate_KeepsTheStoredVariantAndItsHash(bool confident)
    {
        var world = WorldWithTwoHistories();
        var created = await CreateAsync(world, confident);
        var hash = world.Predictions.Items.Single().ParamsHash;
        world.History.Variants.Clear();

        var result = await world.Recalculate().HandleAsync(new RecalculateForecastCommand(world.Project.Id, created.Id, UserEstimateMinutes: Optional.Of<int?>(400)), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        world.History.Variants.ShouldBe([confident ? FeatureVariant.Final : FeatureVariant.Creation]);
        result.Value.Revision.ShouldBe(2);
        result.Value.ConfidentInTask.ShouldBe(confident);
        result.Value.P50Minutes.ShouldBe(created.P50Minutes);
        world.Predictions.Items.Single().ParamsHash.ShouldBe(hash);
    }

    // ---- the backtest -------------------------------------------------------------------------------------------------

    private static HistoricalCoverageCalculator Coverage() => new(new FakeModelProvider(), new ClusterForecastEngine());

    private static readonly ForecastParameters OneCluster = ForecastParameters.Default with { NCl = 1000 };

    [Fact]
    public async Task TheBacktest_UsesTheFeaturesOfTheTargetInTheSameVariant()
    {
        var projectId = Guid.NewGuid();
        var known = ForecastWorld.MakeHistory(80);

        // As they are now the issues have text of another kind: every one still matches the cluster of its own variant.
        var final = new HistorySnapshot(projectId, 1, [.. known.Select(issue => issue with { Tokens = ["invoice", "ledger"], Labels = new HashSet<string>(), Components = new HashSet<string>() })], FeatureVariant.Final);
        var creation = new HistorySnapshot(projectId, 1, known);

        var fromCreation = await Coverage().CalculateAsync(creation, FeatureVariant.Creation, OneCluster, ForecastWorld.HistoryEnd, Ct);
        var fromFinal = await Coverage().CalculateAsync(final, FeatureVariant.Final, OneCluster, ForecastWorld.HistoryEnd, Ct);

        fromCreation.Status.ShouldBe(HistoricalCoverageStatus.Ok);
        fromFinal.Status.ShouldBe(HistoricalCoverageStatus.Ok);
        fromFinal.Refused.ShouldBe(fromCreation.Refused, "a target compared with the features of another variant would find nothing similar and be refused");
        fromFinal.Coverage.ShouldBe(fromCreation.Coverage);
    }

    [Fact]
    public async Task TheBacktest_RefusesAHistoryOfAnotherVariant()
    {
        var creation = new HistorySnapshot(Guid.NewGuid(), 1, ForecastWorld.MakeHistory(80));

        await Should.ThrowAsync<ArgumentException>(() => Coverage().CalculateAsync(creation, FeatureVariant.Final, OneCluster, ForecastWorld.HistoryEnd, Ct));
    }
}
