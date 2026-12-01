using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Planner.Domain.Predictions;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>
/// Migration <c>P17_Backlog</c> (docs/DATABASE.md, 4.11): it only widens the <c>CHECK</c> of <c>linked_source</c>, can be undone on a
/// database that has such links, and the repository finds a user's own forecasts of an issue.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
[Trait("UC", "UC-12")]
public class BacklogSchemaTests : IDisposable
{
    private readonly PostgresFixture _postgres;

    public BacklogSchemaTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DockerFact]
    public async Task Migration_IsAppliedAfterPlan16_AndTheModelMatchesIt()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        var applied = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();

        applied.FindIndex(name => name.EndsWith("_P16_SprintPlanning", StringComparison.Ordinal))
            .ShouldBeLessThan(applied.FindIndex(name => name.EndsWith("_P17_Backlog", StringComparison.Ordinal)));
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    [DockerFact]
    public async Task ALinkFromTheBacklog_IsStored_AndUndoingTheMigrationKeepsItAsManual()
    {
        var world = await PredictionWorld.CreateAsync(_postgres);
        var forecast = world.NewPrediction();
        forecast.LinkTo("SCRUM-900", null, forecast.CreatedAt, LinkSource.Backlog);

        await using (var db = world.OpenContext())
        {
            db.Predictions.Add(forecast);
            await db.SaveChangesAsync(Ct);
        }

        var cs = world.ConnectionString;
        (await Sql.ScalarAsync<string>(cs, "SELECT linked_source FROM planner.prediction")).ShouldBe("backlog");

        await using var context = world.OpenContext();
        var migrator = context.GetService<IMigrator>();
        var migrations = context.Database.GetMigrations().ToList();
        await migrator.MigrateAsync(migrations[migrations.FindIndex(name => name.EndsWith("_P17_Backlog", StringComparison.Ordinal)) - 1], Ct);

        (await Sql.ScalarAsync<string>(cs, "SELECT linked_source FROM planner.prediction")).ShouldBe("manual");
        (await Sql.ScalarAsync<string>(cs, "SELECT linked_external_key FROM planner.prediction")).ShouldBe("SCRUM-900");
        (await Sql.SqlStateOfAsync(cs, "UPDATE planner.prediction SET linked_source = 'backlog'")).ShouldBe("23514");

        await migrator.MigrateAsync(null, Ct);
        (await Sql.SqlStateOfAsync(cs, "UPDATE planner.prediction SET linked_source = 'backlog'")).ShouldBeNull();
    }

    [DockerFact]
    public async Task ListOwnedLinked_GivesOnlyTheUsersForecastsOfThatIssue_NewestFirst()
    {
        var world = await PredictionWorld.CreateAsync(_postgres);
        Guid other;
        await using (var db = world.OpenContext())
        {
            other = await TestData.AddUserAsync(db);
            await db.SaveChangesAsync(Ct);
        }

        var older = Linked(world, world.AuthorId, "SCRUM-900", minutes: 0);
        var newer = Linked(world, world.AuthorId, "SCRUM-900", minutes: 5);
        var anotherIssue = Linked(world, world.AuthorId, "SCRUM-901", minutes: 1);
        var anotherUser = Linked(world, other, "SCRUM-900", minutes: 2);
        newer.ApplyActual(90, newer.CreatedAt);

        await using (var db = world.OpenContext())
        {
            db.Predictions.AddRange(older, newer, anotherIssue, anotherUser);
            await db.SaveChangesAsync(Ct);
        }

        await using var context = world.OpenContext();
        var repository = new PredictionRepository(context);
        var found = await repository.ListOwnedLinkedAsync(world.World.ProjectId, world.AuthorId, "SCRUM-900", Ct);

        found.Select(item => (item.Id, item.ActualEffortMinutes)).ShouldBe([(newer.Id, 90), (older.Id, null)]);
        (await repository.ListOwnedLinkedAsync(Guid.NewGuid(), world.AuthorId, "SCRUM-900", Ct)).ShouldBeEmpty();
    }

    private static Prediction Linked(PredictionWorld world, Guid userId, string key, int minutes)
    {
        var moment = PredictionWorld.AsOf.AddMinutes(minutes);
        var forecast = Prediction.Create(
            world.World.ProjectId,
            userId,
            PredictionWorld.Input,
            PredictionWorld.Parameters,
            1,
            moment,
            world.Run(),
            UserActions.None,
            moment);
        forecast.LinkTo(key, null, forecast.CreatedAt, LinkSource.Backlog);
        return forecast;
    }
}
