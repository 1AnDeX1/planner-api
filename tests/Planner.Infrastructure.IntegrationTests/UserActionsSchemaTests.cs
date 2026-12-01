using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>
/// Migration <c>P17a_UserActions</c> (docs/DATABASE.md, 4.11): the column of the author's actions, filled from the flags of the analogs that
/// existing forecasts kept; its <c>CHECK</c>; and that it can be undone.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
[Trait("UC", "UC-03")]
public class UserActionsSchemaTests : IDisposable
{
    private const string Empty = """{ "excluded": [], "forced": [] }""";

    private readonly PostgresFixture _postgres;

    public UserActionsSchemaTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<string?> ActionsOfAsync(string cs, Guid predictionId)
        => Sql.ScalarAsync<string>(cs, "SELECT user_actions::text FROM planner.prediction WHERE id = @id", ("id", predictionId));

    private static async Task<Guid> AnalogAtRankAsync(string cs, Guid predictionId, int rank)
        => await Sql.ScalarAsync<Guid>(
            cs,
            "SELECT analog_issue_id FROM planner.prediction_analog WHERE prediction_id = @id AND rank = @rank",
            ("id", predictionId),
            ("rank", (short)rank));

    private static Task<int> FlagAsync(string cs, Guid predictionId, int rank, string set)
        => Sql.ExecuteAsync(
            cs,
            $"UPDATE planner.prediction_analog SET {set} WHERE prediction_id = @id AND rank = @rank",
            ("id", predictionId),
            ("rank", (short)rank));

    [DockerFact]
    public async Task Migration_IsApplied_AfterTheOnesBeforeIt()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        var applied = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();

        applied.FindIndex(name => name.EndsWith("_P17_Backlog", StringComparison.Ordinal))
            .ShouldBeLessThan(applied.FindIndex(name => name.EndsWith("_P17a_UserActions", StringComparison.Ordinal)));
    }

    [DockerFact]
    public async Task TheColumn_IsNotNull_DefaultsToNoActions_AndTakesOnlyAnObject()
    {
        var world = await PredictionWorld.CreateAsync(_postgres);
        var saved = await world.SaveNewPredictionAsync();
        var cs = world.ConnectionString;

        JsonAssert.Equivalent(Empty, (await ActionsOfAsync(cs, saved.Id))!);
        await Sql.ExecuteAsync(cs, "UPDATE planner.prediction SET user_actions = DEFAULT");
        JsonAssert.Equivalent(Empty, (await ActionsOfAsync(cs, saved.Id))!);

        foreach (var notAnObject in new[] { "[]", "1", "\"x\"", "true", "null" })
        {
            var refused = await Should.ThrowAsync<PostgresException>(
                () => Sql.ExecuteAsync(cs, "UPDATE planner.prediction SET user_actions = @value::jsonb", ("value", notAnObject)));
            refused.SqlState.ShouldBe("23514", notAnObject);
            refused.ConstraintName.ShouldBe("ck_prediction_user_actions", notAnObject);
        }

        (await Sql.SqlStateOfAsync(cs, "UPDATE planner.prediction SET user_actions = NULL")).ShouldBe("23502");
    }

    [DockerFact]
    public async Task Migration_OnForecastsThatExist_FillsTheActionsFromTheirAnalogs_AndCanBeUndone()
    {
        var world = await PredictionWorld.CreateAsync(_postgres, issueCount: 14);
        var cs = world.ConnectionString;
        var acted = await world.SaveNewPredictionAsync();
        var untouched = await world.SaveNewPredictionAsync();
        var refusal = await world.SaveNewPredictionAsync(Refusal(world));

        // The database as it was before the plan: the actions are only in the flags of the rows.
        await using var db = world.OpenContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        await migrator.MigrateAsync(migrations[migrations.FindIndex(name => name.EndsWith("_P17a_UserActions", StringComparison.Ordinal)) - 1], Ct);

        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'planner' AND column_name = 'user_actions'"))
            .ShouldBe(0L);
        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM pg_constraint WHERE conname = 'ck_prediction_user_actions'")).ShouldBe(0L);

        await FlagAsync(cs, acted.Id, 3, "excluded_by_user = true, exclusion_reason = 'other_technology', exclusion_note = 'a note'");
        await FlagAsync(cs, acted.Id, 1, "excluded_by_user = true, exclusion_note = ''");
        await FlagAsync(cs, acted.Id, 4, "added_manually = true");
        await FlagAsync(cs, acted.Id, 2, "excluded_by_user = true, exclusion_reason = 'too_old', added_manually = true");
        var analogs = new Guid[5];
        for (var rank = 1; rank <= 4; rank++)
        {
            analogs[rank] = await AnalogAtRankAsync(cs, acted.Id, rank);
        }

        await migrator.MigrateAsync(null, Ct);

        // In the order of the ranks; an empty note is no note.
        JsonAssert.Equivalent(
            $$"""
            { "excluded": [ { "issueId": "{{analogs[1]}}", "reason": null, "note": null },
                            { "issueId": "{{analogs[2]}}", "reason": "too_old", "note": null },
                            { "issueId": "{{analogs[3]}}", "reason": "other_technology", "note": "a note" } ],
              "forced": [ "{{analogs[2]}}", "{{analogs[4]}}" ] }
            """,
            (await ActionsOfAsync(cs, acted.Id))!);
        JsonAssert.Equivalent(Empty, (await ActionsOfAsync(cs, untouched.Id))!);
        JsonAssert.Equivalent(Empty, (await ActionsOfAsync(cs, refusal.Id))!);

        // And the application reads what the migration wrote.
        await using var after = world.OpenContext();
        var read = await after.Predictions.AsNoTracking().SingleAsync(p => p.Id == acted.Id, Ct);
        read.UserActions.ShouldBe(new UserActions(
            [
                new UserExclusion(analogs[1], null, null),
                new UserExclusion(analogs[2], ExclusionReason.TooOld, null),
                new UserExclusion(analogs[3], ExclusionReason.OtherTechnology, "a note"),
            ],
            [analogs[2], analogs[4]]));
        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM planner.prediction")).ShouldBe(3L);
    }

    private static ForecastResult Refusal(PredictionWorld world)
    {
        var tooMany = PredictionWorld.Parameters with { NMin = 500 };
        var result = world.Run(parameters: tooMany);
        result.Status.ShouldBe(ForecastStatus.Abstained);
        return result;
    }
}
