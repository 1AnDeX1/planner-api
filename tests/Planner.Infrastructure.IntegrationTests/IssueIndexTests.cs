using Npgsql;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>The indexes of docs/DATABASE.md 4.6-4.8 exist under their documented names, with the documented columns and predicates.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public class IssueIndexTests(PostgresFixture postgres)
{
    private async Task<string> IndexDefinitionAsync(string connectionString, string name)
    {
        var definition = await Sql.ScalarAsync<string>(connectionString, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'planner' AND indexname = @name", ("name", name));
        definition.ShouldNotBeNull($"index {name} is missing");
        return definition;
    }

    [DockerFact]
    public async Task EligibleCompleted_IsPartialAndSortedByCompletionDescending()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var definition = await IndexDefinitionAsync(connectionString, "ix_issue_eligible_completed");

        definition.ShouldContain("(project_id, completed_at DESC)");
        definition.ShouldContain("WHERE");
        definition.ShouldContain("is_eligible");
        definition.ShouldContain("deleted_in_tracker");
    }

    [DockerFact]
    public async Task EligibleType_IsPartial()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var definition = await IndexDefinitionAsync(connectionString, "ix_issue_eligible_type");

        definition.ShouldContain("(project_id, issue_type)");
        definition.ShouldContain("WHERE is_eligible");
    }

    [DockerFact]
    public async Task PersonIndex_IsPartial()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var definition = await IndexDefinitionAsync(connectionString, "ix_issue_person");

        definition.ShouldContain("(primary_person_id)");
        definition.ShouldContain("WHERE (primary_person_id IS NOT NULL)");
    }

    [DockerFact]
    public async Task PlainIssueIndexes_HaveTheDocumentedColumns()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        (await IndexDefinitionAsync(connectionString, "ix_issue_key")).ShouldContain("(project_id, external_key)");
        (await IndexDefinitionAsync(connectionString, "ix_issue_updated")).ShouldContain("(project_id, external_updated_at)");
        (await IndexDefinitionAsync(connectionString, "ix_issue_mapping_version")).ShouldContain("(project_id, active_time_mapping_version)");
        (await IndexDefinitionAsync(connectionString, "ux_issue_project_external_id")).ShouldContain("UNIQUE INDEX");
        (await IndexDefinitionAsync(connectionString, "ux_issue_project_external_id")).ShouldContain("(project_id, external_id)");
    }

    [DockerFact]
    public async Task TrigramIndexes_UseGinWithTrigramOperators()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var summary = await IndexDefinitionAsync(connectionString, "ix_issue_summary_trgm");
        summary.ShouldContain("USING gin");
        summary.ShouldContain("(summary gin_trgm_ops)");

        var key = await IndexDefinitionAsync(connectionString, "ix_issue_key_trgm");
        key.ShouldContain("USING gin");
        key.ShouldContain("(external_key gin_trgm_ops)");
    }

    [DockerFact]
    public async Task FeatureIndexes_AreGinForArraysAndPlainForTheRest()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var components = await IndexDefinitionAsync(connectionString, "ix_issue_features_components");
        components.ShouldContain("USING gin");
        components.ShouldContain("(components)");

        var labels = await IndexDefinitionAsync(connectionString, "ix_issue_features_labels");
        labels.ShouldContain("USING gin");
        labels.ShouldContain("(labels)");

        (await IndexDefinitionAsync(connectionString, "ix_issue_features_issue_type")).ShouldContain("(issue_type)");
        (await IndexDefinitionAsync(connectionString, "ix_issue_features_complexity_mapping_version")).ShouldContain("(complexity_mapping_version)");
    }

    [DockerFact]
    public async Task IntervalIndexes_AreTheDocumentedOnes()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        (await IndexDefinitionAsync(connectionString, "ux_status_interval_issue_seq")).ShouldContain("UNIQUE INDEX");
        (await IndexDefinitionAsync(connectionString, "ux_status_interval_issue_seq")).ShouldContain("(issue_id, seq)");
        (await IndexDefinitionAsync(connectionString, "ix_status_interval_issue_start")).ShouldContain("(issue_id, start_at)");
        (await IndexDefinitionAsync(connectionString, "ix_status_interval_project_status_id")).ShouldContain("(project_status_id)");
    }

    [DockerFact]
    public async Task TrigramSearch_Works_AndUsesTheIndexes()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await world.SaveNewIssueAsync("10001", "SCRUM-1", "Налаштувати експорт звітів у CSV");
        await world.SaveNewIssueAsync("10002", "SCRUM-22", "Fix login redirect after token refresh");

        // Similarity search ("add an analog by name") runs and finds the issue with the closest name.
        var similar = await Sql.ColumnAsync(
            world.ConnectionString,
            "SELECT external_key FROM planner.issue WHERE summary % 'експорт' OR summary ILIKE '%експорт%' ORDER BY external_key");
        similar.ShouldBe(["SCRUM-1"]);

        (await Sql.ColumnAsync(world.ConnectionString, "SELECT external_key FROM planner.issue WHERE external_key ILIKE '%scrum-2%'")).ShouldBe(["SCRUM-22"]);

        await using var connection = new NpgsqlConnection(world.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        (await ExplainAsync(connection, "SELECT id FROM planner.issue WHERE summary ILIKE '%експорт%'")).ShouldContain("ix_issue_summary_trgm");
        (await ExplainAsync(connection, "SELECT id FROM planner.issue WHERE summary % 'експорт'")).ShouldContain("ix_issue_summary_trgm");
        (await ExplainAsync(connection, "SELECT id FROM planner.issue WHERE external_key ILIKE '%scrum-2%'")).ShouldContain("ix_issue_key_trgm");
    }

    [DockerFact]
    public async Task ArrayOverlap_UsesTheGinIndexesOfTheSnapshot()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await world.SaveNewIssueAsync();

        await using var connection = new NpgsqlConnection(world.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        (await ExplainAsync(connection, "SELECT issue_id FROM planner.issue_features WHERE components && ARRAY['api']::text[]")).ShouldContain("ix_issue_features_components");
        (await ExplainAsync(connection, "SELECT issue_id FROM planner.issue_features WHERE labels && ARRAY['csv']::text[]")).ShouldContain("ix_issue_features_labels");
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue_features WHERE components && ARRAY['api']::text[]")).ShouldBe(1);
    }

    [DockerFact]
    public async Task HistoryQuery_UsesThePartialIndexOfEligibleIssues()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await world.SaveNewIssueAsync();

        await using var connection = new NpgsqlConnection(world.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var plan = await ExplainAsync(
            connection,
            $"SELECT id FROM planner.issue WHERE project_id = '{world.ProjectId}' AND is_eligible AND NOT deleted_in_tracker ORDER BY completed_at");

        plan.ShouldContain("ix_issue_eligible_completed");
    }

    // Planner statistics of a tiny table favour a sequential scan; turning it off shows which index the query could use.
    private static async Task<string> ExplainAsync(NpgsqlConnection connection, string sql)
    {
        await using (var set = new NpgsqlCommand("SET enable_seqscan = off", connection))
        {
            await set.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var explain = new NpgsqlCommand("EXPLAIN " + sql, connection);
        await using var reader = await explain.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var lines = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join('\n', lines);
    }
}
