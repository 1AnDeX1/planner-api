using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Anthropic;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>Plan 20 on a real database: the table of the final features, its backfill, the column of a forecast and the migration.</summary>
[Collection(PostgresCollectionDefinition.Name)]
[Trait("Plan", "20")]
public sealed class FeatureVariantPersistenceTests : IDisposable
{
    private readonly PostgresFixture _postgres;

    public FeatureVariantPersistenceTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Everything a row of either table says, but the moment it was built.
    private static Task<List<string>> RowsAsync(string connectionString, string table, string extra = "")
        => Sql.ColumnAsync(
            connectionString,
            $"""
            SELECT concat_ws('|', i.external_key, f.feature_version, f.issue_type, f.components::text, f.labels::text, f.summary, f.description_plain, f.tokens::text{extra})
            FROM planner.{table} f JOIN planner.issue i ON i.id = f.issue_id ORDER BY i.external_key
            """);

    private static async Task<IssueWorld> WorldWithIssuesAsync(PostgresFixture postgres, int usable, int open = 0)
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await using var db = world.OpenContext();
        db.Issues.AddRange(Enumerable.Range(1, usable)
            .Select(i => world.NewIssue((10000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"SCRUM-{i}", $"Export report number {i}")));
        db.Issues.AddRange(Enumerable.Range(usable + 1, open)
            .Select(i => world.NewIssue((10000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture), $"SCRUM-{i}", $"Open issue {i}", isDone: false)));
        await db.SaveChangesAsync(Ct);
        return world;
    }

    [DockerFact]
    public async Task AnUpdateOfAnIssue_RewritesItsFinalRow_AndNotTheRowAtCreation()
    {
        var world = await WorldWithIssuesAsync(_postgres, 1);
        var creation = await RowsAsync(world.ConnectionString, "issue_features", ", f.built_at");
        var final = await RowsAsync(world.ConnectionString, "issue_features_final");
        final.Count.ShouldBe(1);

        await using (var db = world.OpenContext())
        {
            var issue = await db.Issues.SingleAsync(Ct);
            issue.UpdateCurrentState(world.State(summary: "Rewritten after the work"), EligibilitySettings.Default, TestData.Now.AddDays(1));
            await db.SaveChangesAsync(Ct);
        }

        (await RowsAsync(world.ConnectionString, "issue_features", ", f.built_at")).ShouldBe(creation);
        var rewritten = await RowsAsync(world.ConnectionString, "issue_features_final");
        rewritten.Count.ShouldBe(1);
        rewritten[0].ShouldContain("Rewritten after the work");
        rewritten[0].ShouldNotBe(final[0]);
    }

    [DockerFact]
    public async Task TheBackfill_BuildsWhatAnImportWouldHaveBuilt_ForTheUsableIssuesOnly_AndOnce()
    {
        var world = await WorldWithIssuesAsync(_postgres, 5, open: 2);
        var imported = await RowsAsync(world.ConnectionString, "issue_features_final");
        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.issue_features_final");

        await using (var db = world.OpenContext())
        {
            (await ExtractConceptsJobTests.Backfill(db).FillAsync(world.ProjectId, Ct)).Value.ShouldBe(5);
        }

        (await RowsAsync(world.ConnectionString, "issue_features_final")).ShouldBe(imported.Where(row => !row.Contains("Open issue", StringComparison.Ordinal)).ToList());

        await using (var db = world.OpenContext())
        {
            (await ExtractConceptsJobTests.Backfill(db).FillAsync(world.ProjectId, Ct)).Value.ShouldBe(0);
        }
    }

    [DockerFact]
    public async Task TheBackfill_RebuildsAFinalRowOfAnOlderVersion()
    {
        var world = await WorldWithIssuesAsync(_postgres, 3);
        await Sql.ExecuteAsync(world.ConnectionString, "UPDATE planner.issue_features_final SET feature_version = 0, tokens = '{}'");

        await using (var db = world.OpenContext())
        {
            (await ExtractConceptsJobTests.Backfill(db).FillAsync(world.ProjectId, Ct)).Value.ShouldBe(3);
        }

        (await Sql.ScalarAsync<long>(
            world.ConnectionString,
            "SELECT count(*) FROM planner.issue_features_final WHERE feature_version = @v AND cardinality(tokens) > 0",
            ("v", IssueFeatures.CurrentVersion))).ShouldBe(3L);
    }

    [DockerFact]
    public async Task SeveralBackfillsAtOnce_BuildEveryRowOnce()
    {
        var world = await WorldWithIssuesAsync(_postgres, 40);
        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.issue_features_final");

        var built = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(
            async () =>
            {
                await using var db = world.OpenContext();
                var result = await ExtractConceptsJobTests.Backfill(db).FillAsync(world.ProjectId, Ct);
                result.IsSuccess.ShouldBeTrue(result.Error?.Code);
                return result.Value;
            },
            Ct)));

        built.Sum().ShouldBe(40);
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_features_final")).ShouldBe(40L);
    }

    [DockerFact]
    public async Task TheBackfill_WaitsForATransactionThatWritesTheFeatures()
    {
        var world = await WorldWithIssuesAsync(_postgres, 2);
        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.issue_features_final");

        await using var writer = world.OpenContext();
        await using var transaction = await writer.Database.BeginTransactionAsync(Ct);
        await new IssueRepository(writer).LockFeaturesAsync(world.ProjectId, Ct);

        await using var db = world.OpenContext();
        var backfill = ExtractConceptsJobTests.Backfill(db).FillAsync(world.ProjectId, Ct);

        (await Task.WhenAny(backfill, Task.Delay(TimeSpan.FromSeconds(1), Ct))).ShouldNotBeSameAs(backfill, "the writer still holds the lock");
        await transaction.CommitAsync(Ct);
        (await backfill.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Value.ShouldBe(2);
    }

    [DockerFact]
    public async Task TheColumnOfAForecast_DefaultsToCreation_AndAcceptsOnlyTheTwoVariants()
    {
        var world = await PredictionWorld.CreateAsync(_postgres, 14);
        await world.SaveNewPredictionAsync();
        var cs = world.World.ConnectionString;

        (await Sql.ScalarAsync<string>(
            cs,
            "SELECT column_default FROM information_schema.columns WHERE table_schema = 'planner' AND table_name = 'prediction' AND column_name = 'feature_variant' AND is_nullable = 'NO'"))
            !.ShouldContain("creation");
        (await Sql.ScalarAsync<string>(cs, "SELECT feature_variant FROM planner.prediction")).ShouldBe("creation");
        await Sql.ExecuteAsync(cs, "UPDATE planner.prediction SET feature_variant = 'final'");

        var refused = await Should.ThrowAsync<PostgresException>(() => Sql.ExecuteAsync(cs, "UPDATE planner.prediction SET feature_variant = 'latest'"));
        refused.SqlState.ShouldBe("23514");
        refused.ConstraintName.ShouldBe("ck_prediction_feature_variant");
    }

    [DockerFact]
    public async Task TheMigration_OnADatabaseOfPlan15WithData_GivesEveryForecastTheVariantCreation()
    {
        var world = await PredictionWorld.CreateAsync(_postgres, 14);
        await world.SaveNewPredictionAsync();
        await world.SaveNewPredictionAsync();
        var cs = world.World.ConnectionString;
        var creation = await RowsAsync(cs, "issue_features", ", f.built_at");

        await using var db = world.OpenContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var p15 = migrations.Single(name => name.EndsWith("_P15_TrackerIssueCreation", StringComparison.Ordinal));
        await migrator.MigrateAsync(p15, Ct);

        // The database as plan 15 left it: no column, no table, the data in place.
        (await Sql.ScalarAsync<bool>(cs, "SELECT to_regclass('planner.issue_features_final') IS NULL")).ShouldBeTrue();
        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'planner' AND column_name = 'feature_variant'")).ShouldBe(0L);
        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM planner.prediction")).ShouldBe(2L);

        await migrator.MigrateAsync(cancellationToken: Ct);

        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM planner.prediction WHERE feature_variant = 'creation'")).ShouldBe(2L);
        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM planner.issue_features_final")).ShouldBe(0L, "filled from the issues later, in code");
        (await RowsAsync(cs, "issue_features", ", f.built_at")).ShouldBe(creation);

        await using var again = world.OpenContext();
        (await ExtractConceptsJobTests.Backfill(again).FillAsync(world.World.ProjectId, Ct)).Value.ShouldBe(14);
    }
}
