using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>The forecast aggregate through EF: what is stored is what is read back, a recalculation swaps the analogs, a race is detected.</summary>
[Collection(PostgresCollectionDefinition.Name)]
[Trait("UC", "UC-02")]
public class PredictionPersistenceTests : IDisposable
{
    private readonly PostgresFixture _postgres;

    public PredictionPersistenceTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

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

    [Trait("Req", "FR-18")]
    [DockerFact]
    public async Task RoundTrip_OfAForecastWithAnExclusion_KeepsEverything()
    {
        var world = await PredictionWorld.CreateAsync(_postgres, issueCount: 14);
        var excludedId = world.Run().Analogs[0].IssueId;
        var result = world.Run(excluded: [excludedId]);
        var forcedId = result.Analogs[1].IssueId;
        var actions = new UserActions([new UserExclusion(excludedId, ExclusionReason.OtherTechnology, "a note")], [forcedId]);
        var saved = await world.SaveNewPredictionAsync(result, actions);

        var read = await ReadAsync(world, saved.Id);

        result.Analogs.Count.ShouldBe(13, "the top 12 of the cluster, and the next one that takes the place of the excluded");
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
        read.UserEstimateMinutes.ShouldBe(300);
        read.Status.ShouldBe(ForecastStatus.Ok);
        read.AbstainReason.ShouldBeNull();
        read.P15Minutes.ShouldBe(result.P15Minutes);
        read.P50Minutes.ShouldBe(result.P50Minutes);
        read.P85Minutes.ShouldBe(result.P85Minutes);
        read.Source.ShouldBe(ForecastSource.Cluster);
        read.Confidence.ShouldBe(result.Confidence);
        read.RiskLevel.ShouldBe(result.Risk!.Level);
        read.RiskExceedProbability.ShouldBe(result.Risk.ExceedProbability);
        read.AnalogCount.ShouldBe(result.AnalogCount);
        read.ClusterSize.ShouldBe(result.Cluster!.Size);
        read.ClusterSimilarity.ShouldBe(result.Cluster.Similarity);
        read.ClusterMerged.ShouldBe(result.Cluster.Merged);
        read.TextModeUsed.ShouldBe(TextMode.Words);
        read.TextFallback.ShouldBeNull();
        read.Concepts.ShouldBeNull();
        read.PreviousResult.ShouldBeNull();
        read.Engine.ShouldBe("cluster");
        read.ModelVersion.ShouldBe("cluster-1.0");
        read.Parameters.ShouldBe(PredictionWorld.Parameters);
        read.ParamsHash.ShouldBe(PredictionWorld.Parameters.Hash());
        read.IndexVersion.ShouldBe(1);

        read.Analogs.Count.ShouldBe(13);
        foreach (var expected in result.Analogs)
        {
            var row = read.Analogs.Single(a => a.AnalogIssueId == expected.IssueId);
            row.Kind.ShouldBe(AnalogKind.Analog);
            row.Rank.ShouldBe(expected.Rank);
            row.Similarity.ShouldBe(expected.Similarity);
            row.TargetMinutes.ShouldBe(expected.TargetMinutes);
            row.OriginalEstimateMinutes.ShouldBe(expected.OriginalEstimateMinutes);
            row.CompletedAt.ShouldBe(expected.CompletedAt);
            row.ExcludedByUser.ShouldBe(expected.Excluded);
            row.AddedManually.ShouldBe(expected.AddedManually);
            row.WhySimilar.ShouldBe(expected.WhySimilar);
        }

        var excluded = read.Analogs.Single(a => a.AnalogIssueId == excludedId);
        excluded.ExclusionReason.ShouldBe(ExclusionReason.OtherTechnology);
        excluded.ExclusionNote.ShouldBe("a note");
        read.Analogs.Where(a => a.AnalogIssueId != excludedId).ShouldAllBe(a => a.ExclusionReason == null && a.ExclusionNote == null);
        read.UserActions.ShouldBe(actions);

        // The stored form of the column (docs/DATABASE.md, 4.11): the names of the document, the reason spelled as in the database.
        var stored = await Sql.ScalarAsync<string>(
            world.ConnectionString, "SELECT user_actions::text FROM planner.prediction WHERE id = @id", ("id", saved.Id));
        JsonAssert.Equivalent(
            $$"""{ "excluded": [{ "issueId": "{{excludedId}}", "reason": "other_technology", "note": "a note" }], "forced": ["{{forcedId}}"] }""",
            stored!);
    }

    [DockerFact]
    public async Task RoundTrip_OfARefusal_KeepsTheNearestRows()
    {
        var world = await PredictionWorld.CreateAsync(_postgres, issueCount: 8);
        var tooMany = PredictionWorld.Parameters with { NMin = 500 };
        var refusal = new Planner.Domain.Forecasting.Engines.ClusterForecastEngine().Run(
            new ForecastRequest("bug", new HashSet<string>(), new HashSet<string>(), ["export"], null, null, PredictionWorld.AsOf, new HashSet<Guid>(), new HashSet<Guid>()),
            Planner.Domain.Forecasting.Engines.ClusterModelBuilder.Build(world.Snapshot(), tooMany, PredictionWorld.AsOf, TextMode.Words),
            tooMany);
        var saved = await world.SaveNewPredictionAsync(refusal);

        var read = await ReadAsync(world, saved.Id);

        read.Status.ShouldBe(ForecastStatus.Abstained);
        read.AbstainReason.ShouldBe(AbstainReason.TooFewIssues);
        read.P50Minutes.ShouldBeNull();
        read.Source.ShouldBeNull();
        read.RiskLevel.ShouldBeNull();
        read.UserEstimateMinutes.ShouldBe(300);
        read.AnalogCount.ShouldBe(8);
        read.ClusterSize.ShouldBeNull();
        read.Analogs.Count.ShouldBe(5);
        read.Analogs.ShouldAllBe(a => a.Kind == AnalogKind.Nearest && a.WhySimilar == null);
    }

    [DockerFact]
    public async Task Recalculation_SwapsTheAnalogs_AndKeepsThePreviousResult()
    {
        var world = await PredictionWorld.CreateAsync(_postgres, issueCount: 14);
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
                new UserActions([new UserExclusion(excludedId, ExclusionReason.Anomaly, null)], []),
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
        read.PreviousResult.Source.ShouldBe(ForecastSource.Cluster);
        read.AsOf.ShouldBe(saved.AsOf);
        read.Analogs.Count.ShouldBe(13);
        read.Analogs.Single(a => a.AnalogIssueId == excludedId).ExcludedByUser.ShouldBeTrue();
        read.UserActions.ShouldBe(new UserActions([new UserExclusion(excludedId, ExclusionReason.Anomaly, null)], []), "the change of the state is saved");
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.prediction_analog")).ShouldBe(13L);
    }

    [DockerFact]
    public async Task ConcurrentRecalculations_TheSecondOneConflicts_AndLeavesTheFirstOnesAnalogsAlone()
    {
        var world = await PredictionWorld.CreateAsync(_postgres, issueCount: 14);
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
                UserActions.None, PredictionWorld.AsOf.AddMinutes(1));
            await leftRepository.ReplaceAnalogsAsync(leftPrediction.Id, leftPrediction.Analogs, Ct);
            await left.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        // The right one read the same revision and now loses: nothing of it may stay.
        await using (var transaction = await right.Database.BeginTransactionAsync(Ct))
        {
            rightPrediction.Recalculate(
                rightPrediction.ToInput(), 2, world.Run(excluded: [first.Analogs[1].IssueId]),
                UserActions.None, PredictionWorld.AsOf.AddMinutes(2));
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
        var world = await PredictionWorld.CreateAsync(_postgres, issueCount: 14);
        var saved = await world.SaveNewPredictionAsync();

        await using var db = world.OpenContext();
        var repository = new PredictionRepository(db);

        (await repository.GetOwnedAsync(world.World.ProjectId, saved.Id, world.AuthorId, false, Ct)).ShouldNotBeNull();
        (await repository.GetOwnedAsync(world.World.ProjectId, saved.Id, Guid.NewGuid(), false, Ct)).ShouldBeNull();
        (await repository.GetOwnedAsync(Guid.NewGuid(), saved.Id, world.AuthorId, false, Ct)).ShouldBeNull();
    }
}
