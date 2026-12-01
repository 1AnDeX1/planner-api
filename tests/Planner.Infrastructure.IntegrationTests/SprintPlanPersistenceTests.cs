using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Planner.Application.Common;
using Planner.Domain.Predictions;
using Planner.Domain.Sprints;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Queries;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>Migration <c>P16_SprintPlanning</c> and the persistence of the plans (docs/DATABASE.md 4.11 and 4.14).</summary>
[Collection(PostgresCollectionDefinition.Name)]
[Trait("Plan", "16")]
public class SprintPlanPersistenceTests : IDisposable
{
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";

    private readonly PostgresFixture _postgres;

    public SprintPlanPersistenceTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static string Text<T>(T value) => JsonSerializer.Serialize(value);

    private async Task<(PredictionWorld World, Prediction First, Prediction Second, SprintPlan Plan)> SeedAsync()
    {
        var world = await PredictionWorld.CreateAsync(_postgres);
        var first = await world.SaveNewPredictionAsync();
        var second = await world.SaveNewPredictionAsync(world.Run([world.Issues[0].Id]));
        await using var db = world.OpenContext();
        var plan = world.NewSprintPlan("Sprint", first, second);
        db.SprintPlans.Add(plan);
        await db.SaveChangesAsync(Ct);
        return (world, first, second, plan);
    }

    private static Task<long> CountAsync(PredictionWorld world, string table)
        => Sql.ScalarAsync<long>(world.ConnectionString, $"SELECT count(*) FROM planner.{table}");

    // ---- the migration ----------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task Migration_IsAppliedAfterPlan20_AndTheModelMatchesIt()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        var applied = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();

        applied.FindIndex(name => name.EndsWith("_P20_FeatureVariant", StringComparison.Ordinal))
            .ShouldBeLessThan(applied.FindIndex(name => name.EndsWith("_P16_SprintPlanning", StringComparison.Ordinal)));
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    [DockerFact]
    public async Task Migration_OnForecastsThatExist_KeepsThemWithoutASample_AndCanBeUndone()
    {
        var (world, first, _, _) = await SeedAsync();
        await using var db = world.OpenContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(name => name.EndsWith("_P16_SprintPlanning", StringComparison.Ordinal)) - 1];

        await migrator.MigrateAsync(before, Ct);
        (await Sql.ScalarAsync<bool>(world.ConnectionString, "SELECT to_regclass('planner.sprint_plan') IS NULL")).ShouldBeTrue();
        await migrator.MigrateAsync(null, Ct);

        (await CountAsync(world, "prediction")).ShouldBe(2);
        (await CountAsync(world, "sprint_plan")).ShouldBe(0);
        var stored = await db.Predictions.AsNoTracking().SingleAsync(p => p.Id == first.Id, Ct);
        stored.SampleMinutes.ShouldBeNull();
        stored.P50Minutes.ShouldBe(first.P50Minutes);
    }

    // ---- constraints and indexes -------------------------------------------------------------------------------------

    public static TheoryData<string, string> Violations() => new()
    {
        { "UPDATE planner.prediction SET sample_minutes = sample_minutes[2:]", "fewer times than analogs" },
        { "UPDATE planner.prediction SET sample_minutes = sample_minutes || 5", "more times than analogs" },
        { "UPDATE planner.prediction SET sample_minutes = '{}'", "an empty sample of a forecast with analogs" },
        { "UPDATE planner.prediction SET status = 'abstained', abstain_reason = 'too_few_issues', p15_minutes = NULL, p50_minutes = NULL, p85_minutes = NULL", "a refusal with a sample" },
        { "UPDATE planner.sprint_plan SET capacity_minutes = 0", "capacity 0" },
        { "UPDATE planner.sprint_plan SET capacity_minutes = -1", "negative capacity" },
        { "UPDATE planner.sprint_plan SET confidence = 0.8", "a confidence that is not offered" },
        { "UPDATE planner.sprint_plan SET iterations = 1999", "too few iterations" },
        { "UPDATE planner.sprint_plan SET iterations = 50001", "too many iterations" },
        { "UPDATE planner.sprint_plan_item SET position = 0 WHERE position = 1", "position 0" },
    };

    [DockerTheory]
    [MemberData(nameof(Violations))]
    public async Task Check_RejectsAViolation(string sql, string description)
    {
        var (world, _, _, _) = await SeedAsync();

        (await Sql.SqlStateOfAsync(world.ConnectionString, sql)).ShouldBe(CheckViolation, description);
    }

    public static TheoryData<string> ValidChanges() => new()
    {
        "UPDATE planner.prediction SET sample_minutes = NULL",
        "UPDATE planner.sprint_plan SET confidence = 0.5",
        "UPDATE planner.sprint_plan SET confidence = 0.7",
        "UPDATE planner.sprint_plan SET confidence = 0.95",
        "UPDATE planner.sprint_plan SET iterations = 2000",
        "UPDATE planner.sprint_plan SET iterations = 50000",
        "UPDATE planner.sprint_plan SET capacity_minutes = 1",
    };

    [DockerTheory]
    [MemberData(nameof(ValidChanges))]
    public async Task Check_AcceptsAValidChange(string sql)
    {
        var (world, _, _, _) = await SeedAsync();

        (await Sql.SqlStateOfAsync(world.ConnectionString, sql)).ShouldBeNull(sql);
    }

    [DockerFact]
    public async Task ThePositionIsUniqueInAPlan_AndAForecastIsInItOnce()
    {
        var (world, first, _, plan) = await SeedAsync();

        (await Sql.SqlStateOfAsync(world.ConnectionString, "UPDATE planner.sprint_plan_item SET position = 1")).ShouldBe(UniqueViolation);
        (await Sql.SqlStateOfAsync(
            world.ConnectionString,
            "INSERT INTO planner.sprint_plan_item (plan_id, prediction_id, position) VALUES (@plan, @prediction, 3)",
            ("plan", plan.Id),
            ("prediction", first.Id))).ShouldBe(UniqueViolation);
    }

    [DockerTheory]
    [InlineData("ux_sprint_plan_project_owner_name", "UNIQUE", "(project_id, owner_user_id, name)")]
    [InlineData("ux_sprint_plan_item_plan_position", "UNIQUE", "(plan_id, \"position\")")]
    [InlineData("ix_sprint_plan_owner_user_id", "INDEX", "(owner_user_id)")]
    [InlineData("ix_sprint_plan_item_prediction_id", "INDEX", "(prediction_id)")]
    public async Task Index_ExistsWithItsColumns(string name, string kind, string columns)
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        var definition = await Sql.ScalarAsync<string>(connectionString, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'planner' AND indexname = @name", ("name", name));

        definition.ShouldNotBeNull();
        definition.ShouldContain(kind);
        definition.ShouldContain(columns);
    }

    // ---- what is stored ------------------------------------------------------------------------------------------------

    [DockerFact]
    public async Task APlanAndTheSamples_ReadBackAsTheyWereSaved()
    {
        var (world, first, second, plan) = await SeedAsync();
        await using var db = world.OpenContext();

        var stored = await new SprintPlanRepository(db).GetOwnedAsync(world.World.ProjectId, plan.Id, world.AuthorId, track: false, Ct);

        stored.ShouldNotBeNull();
        stored.ForecastIds.ShouldBe([first.Id, second.Id]);
        stored.Name.ShouldBe("Sprint");
        stored.Confidence.ShouldBe(0.85);
        stored.Seed.ShouldBe(42);
        stored.InputHash.ShouldBe(plan.InputHash);
        stored.CreatedAt.ShouldBe(plan.CreatedAt);
        Text(stored.Result).ShouldBe(Text(plan.Result));

        var candidates = await new SprintPlanQueries(db).ListCandidatesAsync(world.World.ProjectId, world.AuthorId, stored.ForecastIds.ToArray(), Ct);
        candidates.Count.ShouldBe(2);
        candidates.Single(c => c.ForecastId == first.Id).SampleMinutes.ShouldBe(first.SampleMinutes);
        candidates.Single(c => c.ForecastId == second.Id).SampleMinutes!.Count.ShouldBe(second.AnalogCount);
        stored.IsStale(candidates).ShouldBeFalse();

        (await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT result->'items'->0->>'confidence' FROM planner.sprint_plan"))
            .ShouldBe(plan.Result.Items[0].Confidence!.Value.ToString().ToLowerInvariant());
    }

    [DockerFact]
    public async Task APlanWithExcludedTasks_ReadsBackWithTheirReasons()
    {
        var world = await PredictionWorld.CreateAsync(_postgres);
        var ok = await world.SaveNewPredictionAsync();
        var refused = await world.SaveNewPredictionAsync(world.Run(parameters: PredictionWorld.Parameters with { NMin = 500 }));
        var old = await world.SaveNewPredictionAsync();
        await Sql.ExecuteAsync(world.ConnectionString, "UPDATE planner.prediction SET sample_minutes = NULL WHERE id = @id", ("id", old.Id));
        await using var db = world.OpenContext();
        var queries = new SprintPlanQueries(db);
        var candidates = (await queries.ListCandidatesAsync(world.World.ProjectId, world.AuthorId, [ok.Id, refused.Id, old.Id], Ct))
            .ToDictionary(c => c.ForecastId);
        var plan = SprintPlan.Create(
            world.World.ProjectId,
            world.AuthorId,
            "Mixed",
            new SprintPlanSettings(100, 0.5, 2_000),
            [candidates[ok.Id], candidates[refused.Id], candidates[old.Id]],
            PredictionWorld.AsOf);
        db.SprintPlans.Add(plan);
        await db.SaveChangesAsync(Ct);

        await using var reading = world.OpenContext();
        var stored = await reading.SprintPlans.AsNoTracking().SingleAsync(Ct);

        stored.Result.Excluded.ShouldBe(plan.Result.Excluded);
        stored.Result.Excluded.Select(item => item.Reason).ShouldBe([SprintExclusionReason.Refused, SprintExclusionReason.SampleUnavailable]);
        (await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT result->'excluded'->1->>'reason' FROM planner.sprint_plan")).ShouldBe("sample_unavailable");
    }

    [DockerFact]
    public async Task TheQueries_NeverReturnForecastsOrPlansOfSomebodyElse()
    {
        var (world, first, _, plan) = await SeedAsync();
        await using var db = world.OpenContext();
        var stranger = await TestData.AddUserAsync(db);
        await db.SaveChangesAsync(Ct);
        var queries = new SprintPlanQueries(db);
        var repository = new SprintPlanRepository(db);

        (await queries.ListCandidatesAsync(world.World.ProjectId, stranger, [first.Id], Ct)).ShouldBeEmpty();
        (await queries.ListCandidatesAsync(Guid.NewGuid(), world.AuthorId, [first.Id], Ct)).ShouldBeEmpty();
        (await queries.ListAsync(world.World.ProjectId, stranger, 1, 20, Ct)).TotalCount.ShouldBe(0);
        (await repository.GetOwnedAsync(world.World.ProjectId, plan.Id, stranger, track: false, Ct)).ShouldBeNull();
        (await repository.NameExistsAsync(world.World.ProjectId, stranger, "Sprint", null, Ct)).ShouldBeFalse();
        (await repository.NameExistsAsync(world.World.ProjectId, world.AuthorId, "Sprint", null, Ct)).ShouldBeTrue();
        (await repository.NameExistsAsync(world.World.ProjectId, world.AuthorId, "Sprint", plan.Id, Ct)).ShouldBeFalse();
        (await repository.NameExistsAsync(world.World.ProjectId, world.AuthorId, "sprint", null, Ct)).ShouldBeFalse("names are compared exactly");
        var listed = (await queries.ListAsync(world.World.ProjectId, world.AuthorId, 1, 20, Ct)).Items.ShouldHaveSingleItem();
        listed.ForecastIds.ShouldBe(plan.ForecastIds);
    }

    [DockerFact]
    public async Task ReplacingTheItems_SwapsPositionsUnderTheUniqueIndex()
    {
        var (world, first, second, plan) = await SeedAsync();

        await using (var db = world.OpenContext())
        {
            var repository = new SprintPlanRepository(db);
            var unitOfWork = new UnitOfWork(db, NullLogger<UnitOfWork>.Instance);
            var result = await unitOfWork.ExecuteAsync(
                async token =>
                {
                    var tracked = (await repository.GetOwnedAsync(world.World.ProjectId, plan.Id, world.AuthorId, track: true, token))!;
                    tracked.Update(
                        "Swapped",
                        tracked.Settings,
                        [PredictionWorld.Candidate(second), PredictionWorld.Candidate(first)],
                        PredictionWorld.AsOf.AddHours(1));
                    await repository.ReplaceItemsAsync(tracked.Id, tracked.Items, token);
                    return Result.Success(Unit.Value);
                },
                Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        }

        await using var reading = world.OpenContext();
        var stored = (await new SprintPlanRepository(reading).GetOwnedAsync(world.World.ProjectId, plan.Id, world.AuthorId, track: false, Ct))!;
        stored.Name.ShouldBe("Swapped");
        stored.ForecastIds.ShouldBe([second.Id, first.Id]);
        (await CountAsync(world, "sprint_plan_item")).ShouldBe(2);
    }

    [DockerFact]
    public async Task TwoPlansOfOneName_SavedAtTheSameMoment_GiveTheCodeOfTheTakenName()
    {
        var (world, first, _, _) = await SeedAsync();
        await using var db = world.OpenContext();

        // The use case did not see the other plan (a race): the unique index says it.
        var result = await new UnitOfWork(db, NullLogger<UnitOfWork>.Instance).ExecuteAsync(
            _ =>
            {
                db.SprintPlans.Add(world.NewSprintPlan("Sprint", first));
                return Task.FromResult(Result.Success(Unit.Value));
            },
            Ct);

        result.Error!.Code.ShouldBe("sprint_plan.name_taken");
        (await CountAsync(world, "sprint_plan")).ShouldBe(1);
    }

    [DockerFact]
    public async Task AChangeOfAPlanSomebodyElseChangedMeanwhile_IsAConcurrencyConflict()
    {
        var (world, first, second, plan) = await SeedAsync();
        await using var db = world.OpenContext();
        var repository = new SprintPlanRepository(db);

        var result = await new UnitOfWork(db, NullLogger<UnitOfWork>.Instance).ExecuteAsync(
            async token =>
            {
                var tracked = (await repository.GetOwnedAsync(world.World.ProjectId, plan.Id, world.AuthorId, track: true, token))!;
                await Sql.ExecuteAsync(world.ConnectionString, "UPDATE planner.sprint_plan SET name = 'Elsewhere'");
                tracked.Recompute([PredictionWorld.Candidate(first), PredictionWorld.Candidate(second)], PredictionWorld.AsOf.AddHours(1));
                return Result.Success(Unit.Value);
            },
            Ct);

        result.Error!.Code.ShouldBe("common.concurrency_conflict");
    }

    /// <summary>
    /// Another request puts a task into the plan between the delete of the old rows and the insert of the new ones: the same task at another
    /// place breaks the key, another task at the same place breaks the unique position. Both are the code of a concurrent change.
    /// </summary>
    [DockerTheory]
    [InlineData("pk_sprint_plan_item")]
    [InlineData("ux_sprint_plan_item_plan_position")]
    public async Task ATaskPutIntoThePlanMeanwhile_IsAConcurrencyConflict(string constraint)
    {
        var (world, first, second, plan) = await SeedAsync();
        var added = await world.SaveNewPredictionAsync();
        var another = await world.SaveNewPredictionAsync();
        var (prediction, position) = constraint == "pk_sprint_plan_item" ? (added.Id, 7) : (another.Id, 3);
        await using var db = world.OpenContext();
        var repository = new SprintPlanRepository(db);

        var result = await new UnitOfWork(db, NullLogger<UnitOfWork>.Instance).ExecuteAsync(
            async token =>
            {
                var tracked = (await repository.GetOwnedAsync(world.World.ProjectId, plan.Id, world.AuthorId, track: true, token))!;
                tracked.Update(
                    "Longer",
                    tracked.Settings,
                    [PredictionWorld.Candidate(first), PredictionWorld.Candidate(second), PredictionWorld.Candidate(added)],
                    PredictionWorld.AsOf.AddHours(1));
                await repository.ReplaceItemsAsync(tracked.Id, tracked.Items, token);

                // A connection of its own, committed at once.
                await Sql.ExecuteAsync(
                    world.ConnectionString,
                    "INSERT INTO planner.sprint_plan_item (plan_id, prediction_id, position) VALUES (@plan, @prediction, @position)",
                    ("plan", plan.Id),
                    ("prediction", prediction),
                    ("position", position));
                return Result.Success(Unit.Value);
            },
            Ct);

        result.Error!.Code.ShouldBe("common.concurrency_conflict");

        // Nothing of the refused change stays: the name and the two old rows, and the row of the other request.
        (await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT name FROM planner.sprint_plan")).ShouldBe("Sprint");
        (await CountAsync(world, "sprint_plan_item")).ShouldBe(3);
    }

    [DockerFact]
    public async Task DeletingAPlan_RemovesItsItems_AndLeavesTheForecasts()
    {
        var (world, _, _, _) = await SeedAsync();

        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.sprint_plan");

        (await CountAsync(world, "sprint_plan_item")).ShouldBe(0);
        (await CountAsync(world, "prediction")).ShouldBe(2);
    }

    [DockerFact]
    public async Task DeletingAForecast_RemovesItsItem_AndThePlanBecomesStale()
    {
        var (world, first, second, plan) = await SeedAsync();

        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.prediction WHERE id = @id", ("id", first.Id));

        await using var db = world.OpenContext();
        var stored = (await new SprintPlanRepository(db).GetOwnedAsync(world.World.ProjectId, plan.Id, world.AuthorId, track: false, Ct))!;
        stored.ForecastIds.ShouldBe([second.Id]);
        stored.IsStale(await new SprintPlanQueries(db).ListCandidatesAsync(world.World.ProjectId, world.AuthorId, stored.ForecastIds.ToArray(), Ct))
            .ShouldBeTrue();
    }

    [DockerFact]
    public async Task DeletingTheOwner_RemovesTheirPlans()
    {
        var (world, _, _, _) = await SeedAsync();
        await using var db = world.OpenContext();
        var owner = await TestData.AddUserAsync(db);
        await db.SaveChangesAsync(Ct);
        await Sql.ExecuteAsync(world.ConnectionString, "UPDATE planner.sprint_plan SET owner_user_id = @owner", ("owner", owner));

        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM identity.asp_net_users WHERE id = @owner", ("owner", owner));

        (await CountAsync(world, "sprint_plan")).ShouldBe(0);
        (await CountAsync(world, "sprint_plan_item")).ShouldBe(0);
    }
}
