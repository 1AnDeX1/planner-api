using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>
/// Migration <c>P15_TrackerIssueCreation</c> on a database that has rows: what exists gets <c>linked_source = 'manual'</c> and
/// <c>allow_issue_creation = false</c>, and the columns accept nothing else than documented (docs/DATABASE.md, 4.1 and 4.11).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
[Trait("UC", "UC-10")]
public class IssueCreationSchemaTests : IDisposable
{
    private static readonly Guid User = Guid.Parse("00000000-0000-0000-0000-0000000015a1");
    private static readonly Guid Connection = Guid.Parse("00000000-0000-0000-0000-0000000015b1");
    private static readonly Guid Project = Guid.Parse("00000000-0000-0000-0000-0000000015c1");
    private static readonly Guid Linked = Guid.Parse("00000000-0000-0000-0000-000000001511");

    private readonly PostgresFixture _postgres;

    public IssueCreationSchemaTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A database as it was before plan 15, with a connection and a linked forecast; then migrated to the latest migration.
    private async Task<string> MigratedWithRowsAsync()
    {
        var cs = await _postgres.CreateDatabaseAsync();
        await Sql.ExecuteAsync(cs, "DROP SCHEMA planner CASCADE; DROP SCHEMA identity CASCADE;");
        await using var db = PostgresFixture.CreateContext(cs);
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        await migrator.MigrateAsync(migrations[migrations.FindIndex(name => name.EndsWith("_P15_TrackerIssueCreation", StringComparison.Ordinal)) - 1], Ct);

        await Sql.ExecuteAsync(
            cs,
            """
            INSERT INTO identity.asp_net_users (id, display_name, created_at, is_active, access_failed_count, email_confirmed, lockout_enabled, phone_number_confirmed, two_factor_enabled)
            VALUES (@user, 'Ann', now(), true, 0, false, false, false, false);

            INSERT INTO planner.tracker_connection (id, owner_user_id, tracker_type, display_name, base_url, auth_mode, encrypted_credentials, status, created_at, updated_at)
            VALUES (@connection, @user, 'fake', 'Demo', 'https://demo.fake.local', 'none', '', 'active', now(), now());

            INSERT INTO planner.project (id, connection_id, external_id, external_key, name, created_at, updated_at, forecast_parameters, eligibility_settings, complexity_mapping, work_day_minutes)
            VALUES (@project, @connection, '10000', 'DEMO', 'Demo project', now(), now(), '{}'::jsonb,
                    '{"minTargetMinutes": 10, "excludedResolutions": []}'::jsonb, '{"source": "auto", "builtAt": null, "rules": []}'::jsonb, 480);

            INSERT INTO planner.prediction (id, project_id, created_by_user_id, created_at, updated_at, revision, title, components, labels, as_of, status, abstain_reason,
                analog_count, engine, model_version, parameters, params_hash, index_version, linked_external_key)
            VALUES (@linked, @project, @user, now(), now(), 1, 'Linked before plan 15', '{}', '{}', now(), 'abstained', 'no_history',
                0, 'cluster', 'cluster-1.0', '{}'::jsonb, 'hash', 1, 'DEMO-1');
            """,
            ("user", User), ("connection", Connection), ("project", Project), ("linked", Linked));

        await migrator.MigrateAsync(null, Ct);
        return cs;
    }

    private static async Task<string> SqlStateOfAsync(string cs, string sql)
        => (await Should.ThrowAsync<PostgresException>(() => Sql.ExecuteAsync(cs, sql))).SqlState;

    [DockerFact]
    public async Task ExistingRows_GetTheDefaults()
    {
        var cs = await MigratedWithRowsAsync();

        (await Sql.ScalarAsync<string>(cs, "SELECT linked_source FROM planner.prediction WHERE id = @id", ("id", Linked))).ShouldBe("manual");
        (await Sql.ScalarAsync<string>(cs, "SELECT linked_external_key FROM planner.prediction WHERE id = @id", ("id", Linked))).ShouldBe("DEMO-1");
        (await Sql.ScalarAsync<bool>(cs, "SELECT allow_issue_creation FROM planner.tracker_connection WHERE id = @id", ("id", Connection))).ShouldBeFalse();
    }

    [DockerFact]
    public async Task TheColumns_AcceptOnlyTheDocumentedValues()
    {
        var cs = await MigratedWithRowsAsync();

        await Sql.ExecuteAsync(cs, "UPDATE planner.prediction SET linked_source = 'created'");
        await Sql.ExecuteAsync(cs, "UPDATE planner.tracker_connection SET allow_issue_creation = true");

        // 'backlog' came with plan 17, which widened the constraint. 23514: check violation.
        await Sql.ExecuteAsync(cs, "UPDATE planner.prediction SET linked_source = 'backlog'");
        (await SqlStateOfAsync(cs, "UPDATE planner.prediction SET linked_source = 'imported'")).ShouldBe("23514");
        (await SqlStateOfAsync(cs, "UPDATE planner.prediction SET linked_source = 'Manual'")).ShouldBe("23514");
        // 23502: not null violation.
        (await SqlStateOfAsync(cs, "UPDATE planner.prediction SET linked_source = NULL")).ShouldBe("23502");
        (await SqlStateOfAsync(cs, "UPDATE planner.tracker_connection SET allow_issue_creation = NULL")).ShouldBe("23502");
    }

    [DockerFact]
    public async Task ARowInsertedWithoutTheColumns_GetsTheDefaults()
    {
        var cs = await MigratedWithRowsAsync();
        var other = Guid.NewGuid();

        await Sql.ExecuteAsync(
            cs,
            """
            INSERT INTO planner.tracker_connection (id, owner_user_id, tracker_type, display_name, base_url, auth_mode, encrypted_credentials, status, created_at, updated_at)
            VALUES (@other, @user, 'fake', 'Second', 'https://second.fake.local', 'none', '', 'active', now(), now())
            """,
            ("other", other), ("user", User));

        (await Sql.ScalarAsync<bool>(cs, "SELECT allow_issue_creation FROM planner.tracker_connection WHERE id = @id", ("id", other))).ShouldBeFalse();
    }
}
