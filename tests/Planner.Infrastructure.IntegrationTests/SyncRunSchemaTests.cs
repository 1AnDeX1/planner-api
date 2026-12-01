using Npgsql;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>Migration <c>P06_Sync</c> against docs/DATABASE.md 4.15: indexes, the one-active-run rule, the CHECK constraints.</summary>
[Collection(PostgresCollectionDefinition.Name)]
[Trait("UC", "UC-01")]
public class SyncRunSchemaTests : IDisposable
{
    private readonly PostgresFixture _postgres;

    public SyncRunSchemaTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    // Every test has a database of its own and so a connection pool of its own; idle connections would count against the server limit.
    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static async Task<Guid> InsertProjectAsync(string connectionString)
    {
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);
        return project.Id;
    }

    private static Task<int> InsertRunAsync(string connectionString, Guid projectId, string kind, string status)
        => Sql.ExecuteAsync(
            connectionString,
            "INSERT INTO planner.sync_run (id, project_id, kind, status, created_at) VALUES (@id, @project, @kind, @status, now())",
            ("id", Guid.NewGuid()),
            ("project", projectId),
            ("kind", kind),
            ("status", status));

    [DockerFact]
    public async Task ActiveRunIndex_IsUniquePerProject_AndPartial()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        var definition = await Sql.ScalarAsync<string>(connectionString, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'planner' AND indexname = 'ux_sync_run_active_project'");

        definition.ShouldNotBeNull();
        definition.ShouldContain("UNIQUE");
        definition.ShouldContain("(project_id)");
        definition.ShouldContain("queued");
        definition.ShouldContain("running");
    }

    [DockerFact]
    public async Task ProjectStartedIndex_IsSortedByStartDescending()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        var definition = await Sql.ScalarAsync<string>(connectionString, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'planner' AND indexname = 'ix_sync_run_project_started'");

        definition.ShouldNotBeNull();
        definition.ShouldContain("(project_id, started_at DESC)");
    }

    [DockerFact]
    public async Task TwoActiveRunsOfOneProject_AreRefused_ButFinishedOnesAreNot()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var projectId = await InsertProjectAsync(connectionString);

        await InsertRunAsync(connectionString, projectId, "full", "succeeded");
        await InsertRunAsync(connectionString, projectId, "full", "failed");
        await InsertRunAsync(connectionString, projectId, "incremental", "queued");

        var thrown = await Should.ThrowAsync<PostgresException>(() => InsertRunAsync(connectionString, projectId, "recompute", "running"));
        thrown.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        thrown.ConstraintName.ShouldBe("ux_sync_run_active_project");

        // Another project is not affected.
        var other = await InsertProjectAsync(connectionString);
        await InsertRunAsync(connectionString, other, "full", "running");
    }

    [DockerTheory]
    [InlineData("weekly", "queued")]
    [InlineData("full", "paused")]
    public async Task KindAndStatus_AreChecked(string kind, string status)
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var projectId = await InsertProjectAsync(connectionString);

        var thrown = await Should.ThrowAsync<PostgresException>(() => InsertRunAsync(connectionString, projectId, kind, status));

        thrown.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
    }

    [DockerFact]
    public async Task CreatedAt_IsRequired()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var projectId = await InsertProjectAsync(connectionString);

        var state = await Sql.SqlStateOfAsync(
            connectionString,
            "INSERT INTO planner.sync_run (id, project_id, kind, status) VALUES (@id, @project, 'full', 'succeeded')",
            ("id", Guid.NewGuid()),
            ("project", projectId));

        state.ShouldBe(PostgresErrorCodes.NotNullViolation);
    }

    [DockerFact]
    public async Task DeletingTheProject_DeletesItsRuns()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        var projectId = await InsertProjectAsync(connectionString);
        await InsertRunAsync(connectionString, projectId, "full", "succeeded");

        await Sql.ExecuteAsync(connectionString, "DELETE FROM planner.project WHERE id = @id", ("id", projectId));

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.sync_run")).ShouldBe(0);
    }
}
