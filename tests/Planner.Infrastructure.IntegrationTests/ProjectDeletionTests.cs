using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Domain.Sync;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Repositories;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>
/// Plan 09: <c>IProjectRepository.DeleteWithDataAsync</c> against the real schema. Every table that refers to the project, directly or
/// through an issue or a prediction, must be emptied; a new table that refers to one of them must make this test fail until the deletion
/// knows about it.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public class ProjectDeletionTests(PostgresFixture postgres) : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The tables the deletion handles by name (the project itself last).
    private static readonly string[] ExpectedGraph =
    [
        "planner.issue", "planner.issue_features", "planner.issue_raw_history", "planner.prediction", "planner.prediction_analog",
        "planner.project", "planner.project_member", "planner.project_status", "planner.status_interval", "planner.sync_run",
    ];

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static readonly (string Table, string Sql)[] Counts =
    [
        ("issue", "SELECT count(*)::int AS \"Value\" FROM planner.issue WHERE project_id = {0}"),
        ("issue_features", "SELECT count(*)::int AS \"Value\" FROM planner.issue_features f JOIN planner.issue i ON i.id = f.issue_id WHERE i.project_id = {0}"),
        ("status_interval", "SELECT count(*)::int AS \"Value\" FROM planner.status_interval s JOIN planner.issue i ON i.id = s.issue_id WHERE i.project_id = {0}"),
        ("issue_raw_history", "SELECT count(*)::int AS \"Value\" FROM planner.issue_raw_history h JOIN planner.issue i ON i.id = h.issue_id WHERE i.project_id = {0}"),
        ("sync_run", "SELECT count(*)::int AS \"Value\" FROM planner.sync_run WHERE project_id = {0}"),
        ("prediction", "SELECT count(*)::int AS \"Value\" FROM planner.prediction WHERE project_id = {0}"),
        ("prediction_analog", "SELECT count(*)::int AS \"Value\" FROM planner.prediction_analog a JOIN planner.prediction p ON p.id = a.prediction_id WHERE p.project_id = {0}"),
        ("project_member", "SELECT count(*)::int AS \"Value\" FROM planner.project_member WHERE project_id = {0}"),
        ("project_status", "SELECT count(*)::int AS \"Value\" FROM planner.project_status WHERE project_id = {0}"),
        ("project", "SELECT count(*)::int AS \"Value\" FROM planner.project WHERE id = {0}"),
    ];

    private static async Task<SortedDictionary<string, int>> RowCountsAsync(Planner.Infrastructure.Persistence.AppDbContext db, Guid projectId)
    {
        var result = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (table, sql) in Counts)
        {
            result[table] = await db.Database.SqlQueryRaw<int>(sql.Replace("{0}", "@p", StringComparison.Ordinal), new NpgsqlParameter("p", projectId)).SingleAsync(Ct);
        }

        return result;
    }

    private async Task<PredictionWorld> SeedEverythingAsync()
    {
        var world = await PredictionWorld.CreateAsync(postgres, 14);
        await world.SaveNewPredictionAsync();
        await world.SaveNewPredictionAsync();

        await using var db = world.OpenContext();
        var store = new IssueRawHistoryStore(db);
        foreach (var issue in world.Issues.Take(3))
        {
            await store.UpsertAsync(issue.Id, "[]", "fake-1", TestData.Now, Ct);
        }

        var run = SyncRun.Queue(world.World.ProjectId, SyncKind.Full, null, TestData.Now);
        run.Start(TestData.Now, null);
        run.Succeed(TestData.Now, null, 14, 0);
        db.SyncRuns.Add(run);
        await db.SaveChangesAsync(Ct);
        return world;
    }

    [DockerFact]
    public async Task DeleteWithData_EmptiesEveryTableThatReferToTheProject_AndKeepsTheConnectionAndItsPeople()
    {
        var world = await SeedEverythingAsync();
        var projectId = world.World.ProjectId;

        await using (var check = world.OpenContext())
        {
            var before = await RowCountsAsync(check, projectId);
            before.ShouldAllBe(pair => pair.Value > 0, "the seed must put rows in every table, otherwise the test proves nothing: " + string.Join(", ", before.Where(p => p.Value == 0).Select(p => p.Key)));
        }

        await using (var db = world.OpenContext())
        {
            var deleted = await new ProjectRepository(db).DeleteWithDataAsync(projectId, Ct);
            deleted.ShouldBe(14);
        }

        await using (var after = world.OpenContext())
        {
            (await RowCountsAsync(after, projectId)).ShouldAllBe(pair => pair.Value == 0);
            (await after.TrackerPeople.AsNoTracking().CountAsync(person => person.ConnectionId == world.World.ConnectionId, Ct)).ShouldBe(2);
            (await after.TrackerConnections.AsNoTracking().CountAsync(connection => connection.Id == world.World.ConnectionId, Ct)).ShouldBe(1);
        }
    }

    [DockerFact]
    public async Task DeleteWithData_InsideATransactionThatIsRolledBack_ChangesNothing()
    {
        var world = await SeedEverythingAsync();
        var projectId = world.World.ProjectId;
        SortedDictionary<string, int> before;
        await using (var check = world.OpenContext())
        {
            before = await RowCountsAsync(check, projectId);
        }

        await using (var db = world.OpenContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await new ProjectRepository(db).DeleteWithDataAsync(projectId, Ct);
            (await RowCountsAsync(db, projectId)).ShouldAllBe(pair => pair.Value == 0, "inside the transaction it is all gone");
            await transaction.RollbackAsync(Ct);
        }

        await using var after = world.OpenContext();
        (await RowCountsAsync(after, projectId)).ShouldBe(before);
    }

    [DockerFact]
    public async Task DeleteWithData_ACommittedTransactionOfTheCaller_IsHonored()
    {
        var world = await SeedEverythingAsync();
        var projectId = world.World.ProjectId;

        await using (var db = world.OpenContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await new ProjectRepository(db).DeleteWithDataAsync(projectId, Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var after = world.OpenContext();
        (await RowCountsAsync(after, projectId)).ShouldAllBe(pair => pair.Value == 0);
    }

    [DockerFact]
    public async Task DeleteWithData_ForAProjectThatDoesNotExist_DeletesNothing()
    {
        var world = await SeedEverythingAsync();

        await using (var db = world.OpenContext())
        {
            (await new ProjectRepository(db).DeleteWithDataAsync(Guid.NewGuid(), Ct)).ShouldBe(0);
        }

        await using var after = world.OpenContext();
        (await RowCountsAsync(after, world.World.ProjectId)).ShouldAllBe(pair => pair.Value > 0);
    }

    [DockerFact]
    public async Task Schema_OnlyTheTablesTheDeletionKnowsAreReachableFromProjectByForeignKeys()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        // Every table with a foreign key to the project, to such a table, and so on.
        var reachable = await db.Database.SqlQueryRaw<string>(
                """
                WITH RECURSIVE graph(oid) AS (
                    SELECT 'planner.project'::regclass::oid
                    UNION
                    SELECT c.conrelid FROM pg_constraint c JOIN graph g ON c.confrelid = g.oid WHERE c.contype = 'f'
                )
                SELECT n.nspname || '.' || r.relname AS "Value"
                FROM graph g JOIN pg_class r ON r.oid = g.oid JOIN pg_namespace n ON n.oid = r.relnamespace
                ORDER BY 1
                """)
            .ToListAsync(Ct);

        // If this fails: a table that refers to the project (or to an issue, a prediction, a status) must be added to
        // ProjectRepository.DeleteWithDataAsync and to ExpectedGraph.
        reachable.Order(StringComparer.Ordinal).ShouldBe(ExpectedGraph);
    }

    [DockerFact]
    public async Task Schema_TheForeignKeysThatWouldBlockOrderedDeletion_AreTheDeferredOnes()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        // Foreign keys whose rule is NO ACTION / RESTRICT and that point at tables the deletion removes before their own children:
        // they are exactly the two deferred ones (checked at the commit), so the order of the statements does not matter to them.
        var blocking = await db.Database.SqlQueryRaw<string>(
                """
                SELECT child.relname || '.' || a.attname || ' -> ' || parent.relname || ' deferred=' || c.condeferred AS "Value"
                FROM pg_constraint c
                JOIN pg_class child ON child.oid = c.conrelid
                JOIN pg_class parent ON parent.oid = c.confrelid
                JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ANY (c.conkey)
                WHERE c.contype = 'f'
                  AND c.confdeltype IN ('a', 'r')
                  AND c.confrelid IN ('planner.issue'::regclass, 'planner.project_status'::regclass, 'planner.prediction'::regclass, 'planner.project'::regclass)
                ORDER BY 1
                """)
            .ToListAsync(Ct);

        blocking.Order(StringComparer.Ordinal).ShouldBe(
            [
                "prediction_analog.analog_issue_id -> issue deferred=true",
                "status_interval.project_status_id -> project_status deferred=true",
            ]);
    }
}
