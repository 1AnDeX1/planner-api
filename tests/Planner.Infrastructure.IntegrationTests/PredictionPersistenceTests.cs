using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>The forecast aggregate through EF: what is stored is what is read back, a recalculation swaps the analogs, a race is detected.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public class PredictionPersistenceTests(PostgresFixture postgres) : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static async Task<Prediction> ReadAsync(PredictionWorld world, Guid id)
    {
        await using var db = world.OpenContext();
        return await db.Predictions.AsNoTracking().Include(p => p.Analogs).SingleAsync(p => p.Id == id, Ct);
    }

    [DockerFact]
    public async Task RoundTrip_OfAForecastWithAnExclusion_KeepsEverything()
    {
        var world = await PredictionWorld.CreateAsync(postgres, issueCount: 14);
        var excludedId = world.Run().Analogs[0].IssueId;
        var hintedId = world.Run().Analogs[1].IssueId;
        var result = world.Run(excluded: [excludedId], hints: new Dictionary<Guid, WeightHint> { [hintedId] = WeightHint.More });
        var exclusions = new Dictionary<Guid, ExclusionInfo> { [excludedId] = new(ExclusionReason.OtherTechnology, "a note") };
        var saved = await world.SaveNewPredictionAsync(result, exclusions);

        var read = await ReadAsync(world, saved.Id);

        result.Analogs.Count.ShouldBe(13, "the top 12 of the pool, and the next one that takes the place of the excluded");
        read.ProjectId.ShouldBe(world.World.ProjectId);
        read.CreatedByUserId.ShouldBe(world.AuthorId);
        read.CreatedAt.ShouldBe(saved.CreatedAt);
        read.AsOf.ShouldBe(saved.AsOf);
        read.Revision.ShouldBe(1);
        read.Title.ShouldBe(PredictionWorld.Input.Title);
        read.Description.ShouldBe(PredictionWorld.Input.Description);
        read.IssueType.ShouldBe("bug");
        read.Components.ShouldBe(["backend"]);
        read.Labels.ShouldBe(["csv"]);
        read.Complexity.ShouldBe(6);
        read.UserEstimateMinutes.ShouldBe(300);
        read.Status.ShouldBe(ForecastStatus.Ok);
        read.AbstainReason.ShouldBeNull();
        read.P15Minutes.ShouldBe(result.P15Minutes);
        read.P50Minutes.ShouldBe(result.P50Minutes);
        read.P85Minutes.ShouldBe(result.P85Minutes);
        read.Source.ShouldBe(ForecastSource.Simple);
        read.Confidence.ShouldBe(result.Confidence);
        read.Z.ShouldBeNull();
        read.RiskLevel.ShouldBe(result.Risk!.Level);
        read.RiskExceedProbability.ShouldBe(result.Risk.ExceedProbability);
        read.EffectiveAnalogCount.ShouldBe(result.EffectiveAnalogCount);
        read.UsableIssueCount.ShouldBe(result.UsableIssueCount);
        read.Calibrated.ShouldBeFalse();
        read.Breakdown.ShouldBeNull();
        read.PreviousResult.ShouldBeNull();
        read.Engine.ShouldBe("simple");
        read.ModelVersion.ShouldBe("simple-1.0");
        read.Parameters.ShouldBe(PredictionWorld.Parameters);
        read.ParamsHash.ShouldBe(PredictionWorld.Parameters.Hash());
        read.IndexVersion.ShouldBe(1);

        read.Analogs.Count.ShouldBe(13);
        foreach (var expected in result.Analogs)
        {
            var row = read.Analogs.Single(a => a.AnalogIssueId == expected.IssueId);
            row.Kind.ShouldBe(AnalogKind.Analog);
            row.Rank.ShouldBe(expected.Rank);
            row.Distance.ShouldBe(expected.Distance);
            row.Similarity.ShouldBe(expected.Similarity);
            row.Weight.ShouldBe(expected.Weight);
            row.ActiveMinutes.ShouldBe(expected.ActiveMinutes);
            row.OriginalEstimateMinutes.ShouldBe(expected.OriginalEstimateMinutes);
            row.CompletedAt.ShouldBe(expected.CompletedAt);
            row.WeightHint.ShouldBe(expected.Hint);
            row.ExcludedByUser.ShouldBe(expected.Excluded);
            row.AddedManually.ShouldBe(expected.AddedManually);
            row.WhySimilar.ShouldBe(expected.WhySimilar);
            row.Contribution.ShouldBe(expected.Contribution);
        }

        var excluded = read.Analogs.Single(a => a.AnalogIssueId == excludedId);
        excluded.ExclusionReason.ShouldBe(ExclusionReason.OtherTechnology);
        excluded.ExclusionNote.ShouldBe("a note");
        excluded.Weight.ShouldBe(0.0);
        read.Analogs.Single(a => a.AnalogIssueId == hintedId).WeightHint.ShouldBe(WeightHint.More);
        read.Analogs.Where(a => a.AnalogIssueId != excludedId).ShouldAllBe(a => a.ExclusionReason == null && a.ExclusionNote == null);
    }

    [DockerFact]
    public async Task RoundTrip_OfARefusal_KeepsTheNearestRows()
    {
        var world = await PredictionWorld.CreateAsync(postgres, issueCount: 8);
        var refusal = new Planner.Domain.Forecasting.Engines.SimpleForecastEngine(Planner.Domain.Forecasting.Engines.SimpleEngineSettings.Default)
            .Run(
                new ForecastRequest("bug", new HashSet<string>(), new HashSet<string>(), 6, new HashSet<string>(["export"]), null, PredictionWorld.AsOf,
                    new HashSet<Guid>(), new Dictionary<Guid, WeightHint>(), new HashSet<Guid>()),
                world.Snapshot(),
                PredictionWorld.Parameters with { NMin = 500 });
        var saved = await world.SaveNewPredictionAsync(refusal);

        var read = await ReadAsync(world, saved.Id);

        read.Status.ShouldBe(ForecastStatus.Abstained);
        read.AbstainReason.ShouldBe(AbstainReason.TooFewIssues);
        read.P50Minutes.ShouldBeNull();
        read.Source.ShouldBeNull();
        read.RiskLevel.ShouldBeNull();
        read.UserEstimateMinutes.ShouldBe(300);
        read.UsableIssueCount.ShouldBe(8);
        read.Analogs.Count.ShouldBe(5);
        read.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Nearest && a.Weight == 0 && a.Contribution == null && a.WhySimilar.Count == 0);
    }

    [DockerFact]
    public async Task Recalculation_SwapsTheAnalogs_AndKeepsThePreviousResult()
    {
        var world = await PredictionWorld.CreateAsync(postgres, issueCount: 14);
        var first = world.Run();
        var saved = await world.SaveNewPredictionAsync(first);
        var excludedId = first.Analogs[0].IssueId;

        await using (var db = world.OpenContext())
        {
            var repository = new PredictionRepository(db);
            var prediction = (await repository.GetOwnedAsync(world.World.ProjectId, saved.Id, world.AuthorId, track: true, Ct))!;
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);

            prediction.Recalculate(
                prediction.ToInput() with { UserEstimateMinutes = 200 },
                2,
                world.Run(excluded: [excludedId], estimate: 200),
                new Dictionary<Guid, ExclusionInfo> { [excludedId] = new(ExclusionReason.Anomaly, null) },
                PredictionWorld.AsOf.AddMinutes(5));
            await repository.ReplaceAnalogsAsync(prediction.Id, prediction.Analogs, Ct);
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        var read = await ReadAsync(world, saved.Id);
        read.Revision.ShouldBe(2);
        read.IndexVersion.ShouldBe(2);
        read.UserEstimateMinutes.ShouldBe(200);
        read.PreviousResult.ShouldNotBeNull();
        read.PreviousResult.Revision.ShouldBe(1);
        read.PreviousResult.P50Minutes.ShouldBe(first.P50Minutes);
        read.PreviousResult.RiskLevel.ShouldBe(first.Risk!.Level);
        read.PreviousResult.ExceedProbability.ShouldBe(first.Risk.ExceedProbability);
        read.PreviousResult.Source.ShouldBe(ForecastSource.Simple);
        read.AsOf.ShouldBe(saved.AsOf);
        read.Analogs.Count.ShouldBe(13);
        read.Analogs.Single(a => a.AnalogIssueId == excludedId).ExcludedByUser.ShouldBeTrue();
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.prediction_analog")).ShouldBe(13L);
    }

    [DockerFact]
    public async Task ConcurrentRecalculations_TheSecondOneConflicts_AndLeavesTheFirstOnesAnalogsAlone()
    {
        var world = await PredictionWorld.CreateAsync(postgres, issueCount: 14);
        var saved = await world.SaveNewPredictionAsync();
        var first = world.Run();

        await using var left = world.OpenContext();
        await using var right = world.OpenContext();
        var leftRepository = new PredictionRepository(left);
        var rightRepository = new PredictionRepository(right);
        var leftPrediction = (await leftRepository.GetOwnedAsync(world.World.ProjectId, saved.Id, world.AuthorId, true, Ct))!;
        var rightPrediction = (await rightRepository.GetOwnedAsync(world.World.ProjectId, saved.Id, world.AuthorId, true, Ct))!;

        // The left recalculation commits first: the first analog is excluded.
        await using (var transaction = await left.Database.BeginTransactionAsync(Ct))
        {
            leftPrediction.Recalculate(
                leftPrediction.ToInput(), 2, world.Run(excluded: [first.Analogs[0].IssueId]),
                new Dictionary<Guid, ExclusionInfo>(), PredictionWorld.AsOf.AddMinutes(1));
            await leftRepository.ReplaceAnalogsAsync(leftPrediction.Id, leftPrediction.Analogs, Ct);
            await left.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        // The right one read the same revision and now loses: nothing of it may stay.
        await using (var transaction = await right.Database.BeginTransactionAsync(Ct))
        {
            rightPrediction.Recalculate(
                rightPrediction.ToInput(), 2, world.Run(excluded: [first.Analogs[1].IssueId]),
                new Dictionary<Guid, ExclusionInfo>(), PredictionWorld.AsOf.AddMinutes(2));
            await rightRepository.ReplaceAnalogsAsync(rightPrediction.Id, rightPrediction.Analogs, Ct);

            await Should.ThrowAsync<DbUpdateConcurrencyException>(() => right.SaveChangesAsync(Ct));
        }

        var read = await ReadAsync(world, saved.Id);
        read.Revision.ShouldBe(2);
        read.Analogs.Single(a => a.AnalogIssueId == first.Analogs[0].IssueId).ExcludedByUser.ShouldBeTrue();
        read.Analogs.Single(a => a.AnalogIssueId == first.Analogs[1].IssueId).ExcludedByUser.ShouldBeFalse();
        read.Analogs.Count.ShouldBe(13);
    }

    [DockerFact]
    public async Task GetOwned_OfSomebodyElsesForecast_FindsNothing()
    {
        var world = await PredictionWorld.CreateAsync(postgres, issueCount: 14);
        var saved = await world.SaveNewPredictionAsync();

        await using var db = world.OpenContext();
        var repository = new PredictionRepository(db);

        (await repository.GetOwnedAsync(world.World.ProjectId, saved.Id, world.AuthorId, false, Ct)).ShouldNotBeNull();
        (await repository.GetOwnedAsync(world.World.ProjectId, saved.Id, Guid.NewGuid(), false, Ct)).ShouldBeNull();
        (await repository.GetOwnedAsync(Guid.NewGuid(), saved.Id, world.AuthorId, false, Ct)).ShouldBeNull();
    }
}
