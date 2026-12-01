using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>
/// Migration <c>P18_SyncSchedule</c> (docs/DATABASE.md, 4.3): the schedule of a project, its default and its <c>CHECK</c>; projects that
/// exist get <c>off</c>; it can be undone.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
[Trait("UC", "UC-09")]
public class SyncScheduleSchemaTests : IDisposable
{
    private readonly PostgresFixture _postgres;

    public SyncScheduleSchemaTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<string?> ModeOfAsync(string cs, Guid projectId)
        => Sql.ScalarAsync<string>(cs, "SELECT auto_sync_mode FROM planner.project WHERE id = @id", ("id", projectId));

    [DockerFact]
    public async Task TheMigrationsOfPlan18_AreTheLatest_AndTheModelMatchesThem()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        var applied = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();

        applied[^2].ShouldEndWith("_P18_SyncSchedule");
        applied[^1].ShouldEndWith("_P18_ConnectionCredentialsTime");
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    [DockerFact]
    public async Task TheTimeOfTheCredentials_IsEmptyForConnectionsThatExist_IsKeptWhenTheyAreReplaced_AndCanBeUndone()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        var cs = world.ConnectionString;
        const string Column = "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'planner' AND table_name = 'tracker_connection' AND column_name = 'credentials_updated_at'";
        await using var db = world.OpenContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();

        await migrator.MigrateAsync(migrations[migrations.FindIndex(name => name.EndsWith("_P18_ConnectionCredentialsTime", StringComparison.Ordinal)) - 1], Ct);
        (await Sql.ScalarAsync<long>(cs, Column)).ShouldBe(0L);

        await migrator.MigrateAsync(null, Ct);
        (await Sql.ScalarAsync<long>(cs, Column)).ShouldBe(1L);

        await using (var write = world.OpenContext())
        {
            var connection = await write.TrackerConnections.SingleAsync(c => c.Id == world.ConnectionId, Ct);
            connection.CredentialsUpdatedAt.ShouldBeNull();
            connection.ReplaceCredentials("other", TestData.Now);
            await write.SaveChangesAsync(Ct);
        }

        await using var read = world.OpenContext();
        (await read.TrackerConnections.AsNoTracking().SingleAsync(c => c.Id == world.ConnectionId, Ct)).CredentialsUpdatedAt.ShouldBe(TestData.Now);
    }

    [DockerFact]
    public async Task TheColumn_IsNotNull_DefaultsToOff_AndTakesTheFourModesOnly()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        var cs = world.ConnectionString;

        (await ModeOfAsync(cs, world.ProjectId)).ShouldBe("off");

        foreach (var mode in new[] { AutoSyncMode.Hourly, AutoSyncMode.Every6h, AutoSyncMode.Daily, AutoSyncMode.Off })
        {
            await using (var write = world.OpenContext())
            {
                var project = await write.Projects.SingleAsync(p => p.Id == world.ProjectId, Ct);
                project.ChangeAutoSyncMode(mode, TestData.Now);
                await write.SaveChangesAsync(Ct);
            }

            await using var read = world.OpenContext();
            (await read.Projects.AsNoTracking().SingleAsync(p => p.Id == world.ProjectId, Ct)).AutoSyncMode.ShouldBe(mode);
        }

        await Sql.ExecuteAsync(cs, "UPDATE planner.project SET auto_sync_mode = 'every_6h'");
        await Sql.ExecuteAsync(cs, "UPDATE planner.project SET auto_sync_mode = DEFAULT");
        (await ModeOfAsync(cs, world.ProjectId)).ShouldBe("off");

        foreach (var unknown in new[] { "every6h", "weekly", "Hourly", "" })
        {
            var refused = await Should.ThrowAsync<PostgresException>(
                () => Sql.ExecuteAsync(cs, "UPDATE planner.project SET auto_sync_mode = @mode", ("mode", unknown)));
            refused.SqlState.ShouldBe("23514", unknown);
            refused.ConstraintName.ShouldBe("ck_project_auto_sync_mode", unknown);
        }

        (await Sql.SqlStateOfAsync(cs, "UPDATE planner.project SET auto_sync_mode = NULL")).ShouldBe("23502");
    }

    [DockerFact]
    public async Task Migration_OnProjectsThatExist_SwitchesNoScheduleOn_AndCanBeUndone()
    {
        var world = await IssueWorld.CreateAsync(_postgres);
        var cs = world.ConnectionString;
        await using var db = world.OpenContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();

        await migrator.MigrateAsync(migrations[migrations.FindIndex(name => name.EndsWith("_P18_SyncSchedule", StringComparison.Ordinal)) - 1], Ct);

        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM information_schema.columns WHERE table_schema = 'planner' AND column_name = 'auto_sync_mode'"))
            .ShouldBe(0L);
        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM pg_constraint WHERE conname = 'ck_project_auto_sync_mode'")).ShouldBe(0L);

        await migrator.MigrateAsync(null, Ct);

        (await ModeOfAsync(cs, world.ProjectId)).ShouldBe("off");
        (await Sql.ScalarAsync<long>(cs, "SELECT count(*) FROM planner.project")).ShouldBe(1L);
    }
}
