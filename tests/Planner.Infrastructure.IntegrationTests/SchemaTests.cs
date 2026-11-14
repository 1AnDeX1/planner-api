using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Conversions;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public partial class SchemaTests(PostgresFixture postgres)
{
    [DockerFact]
    public async Task Migrations_ApplyToAnEmptyDatabase()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        var applied = await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken);

        applied.ShouldContain(migration => migration.EndsWith("P02_Initial", StringComparison.Ordinal));
        applied.ShouldContain(migration => migration.EndsWith("P04_Issues", StringComparison.Ordinal));
        (await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }

    [DockerFact]
    public async Task Migrations_AreAppliedToABrandNewDatabaseByMigrateAsync()
    {
        // The template database is migrated by the fixture; this proves the same path works from a database with nothing in it.
        var connectionString = await postgres.CreateDatabaseAsync();
        await Sql.ExecuteAsync(connectionString, "DROP SCHEMA planner CASCADE; DROP SCHEMA identity CASCADE;");
        await using var db = PostgresFixture.CreateContext(connectionString);

        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project")).ShouldBe(0);
    }

    [DockerFact]
    public async Task EfModel_HasNoPendingChangesComparedToMigrations()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        db.Database.HasPendingModelChanges().ShouldBeFalse("add a migration for the model change (dotnet ef migrations add ...)");
    }

    [DockerFact]
    public async Task AllTablesOfThePlanExist_AndThereAreNoRoleTables()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var tables = await Sql.ColumnAsync(
            connectionString,
            "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_schema IN ('planner', 'identity') AND table_type = 'BASE TABLE'");

        tables.ShouldContain("planner.tracker_connection");
        tables.ShouldContain("planner.tracker_person");
        tables.ShouldContain("planner.project");
        tables.ShouldContain("planner.project_status");
        tables.ShouldContain("planner.project_member");
        tables.ShouldContain("planner.audit_log");
        tables.ShouldContain("identity.asp_net_users");
        tables.ShouldContain("identity.asp_net_user_claims");
        tables.ShouldContain("identity.asp_net_user_logins");
        tables.ShouldContain("identity.asp_net_user_tokens");
        tables.ShouldContain("identity.refresh_token");
        tables.ShouldNotContain(table => table.Contains("role", StringComparison.OrdinalIgnoreCase) && table.StartsWith("identity.", StringComparison.Ordinal));
        tables.ShouldContain("planner.issue");
        tables.ShouldContain("planner.issue_features");
        tables.ShouldContain("planner.status_interval");
        tables.ShouldContain("planner.issue_raw_history");
        tables.ShouldContain("planner.sync_run");
        tables.ShouldContain("planner.prediction");
        tables.ShouldContain("planner.prediction_analog");
        foreach (var later in new[] { "sprint", "sprint_forecast", "calibration_state" })
        {
            tables.ShouldNotContain($"planner.{later}", "tables of later plans must not be created yet");
        }
    }

    [DockerFact]
    public async Task PgTrgmExtension_IsInstalled()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        (await Sql.ScalarAsync<string>(connectionString, "SELECT extname FROM pg_extension WHERE extname = 'pg_trgm'")).ShouldBe("pg_trgm");
    }

    [DockerFact]
    public async Task IdentityUsers_HaveTheDocumentedExtraColumns()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var columns = await Sql.ColumnAsync(
            connectionString,
            "SELECT column_name || ':' || is_nullable FROM information_schema.columns WHERE table_schema = 'identity' AND table_name = 'asp_net_users'");

        columns.ShouldContain("display_name:NO");
        columns.ShouldContain("is_active:NO");
        columns.ShouldContain("created_at:NO");
        columns.ShouldContain("last_login_at:YES");
    }

    [DockerFact]
    public async Task AuditLog_IdColumn_IsGeneratedAlwaysAsIdentity()
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var generation = await Sql.ScalarAsync<string>(
            connectionString,
            "SELECT is_identity || ':' || identity_generation FROM information_schema.columns WHERE table_schema = 'planner' AND table_name = 'audit_log' AND column_name = 'id'");

        generation.ShouldBe("YES:ALWAYS");
    }

    public static TheoryData<string, string, Type> EnumColumnCases() => new()
    {
        { "tracker_connection", "tracker_type", typeof(TrackerType) },
        { "tracker_connection", "auth_mode", typeof(AuthMode) },
        { "tracker_connection", "status", typeof(ConnectionStatus) },
        { "project_status", "tracker_category", typeof(TrackerCategory) },
        { "project_status", "role", typeof(StatusRole) },
        { "project_status", "role_source", typeof(RoleSource) },
        { "project_member", "role", typeof(ProjectRole) },
    };

    [DockerTheory]
    [MemberData(nameof(EnumColumnCases))]
    public async Task CheckConstraint_AllowsExactlyTheValuesOfTheEnum(string table, string column, Type enumType)
    {
        var connectionString = await postgres.CreateDatabaseAsync();

        var definition = await Sql.ScalarAsync<string>(
            connectionString,
            "SELECT pg_get_constraintdef(c.oid) FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid JOIN pg_namespace n ON n.oid = t.relnamespace WHERE n.nspname = 'planner' AND t.relname = @table AND c.conname = @name",
            ("table", table),
            ("name", $"ck_{table}_{column}"));

        definition.ShouldNotBeNull($"ck_{table}_{column} is missing");
        var allowed = QuotedValue().Matches(definition).Select(match => match.Groups[1].Value).Order().ToArray();
        var expected = (IReadOnlyList<string>)typeof(DatabaseEnums).GetMethod(nameof(DatabaseEnums.Values))!
            .MakeGenericMethod(enumType).Invoke(null, null)!;
        allowed.ShouldBe(expected.Order().ToArray());
    }

    [Fact]
    public void EnumSpelling_FollowsTheDatabaseDocument()
    {
        DatabaseEnums.Values<TrackerType>().ShouldBe(["jira", "azure_devops", "fake"]);
        DatabaseEnums.Values<AuthMode>().ShouldBe(["api_token", "oauth", "pat", "none"]);
        DatabaseEnums.Values<ConnectionStatus>().ShouldBe(["active", "invalid", "revoked"]);
        DatabaseEnums.Values<TrackerCategory>().ShouldBe(["to_do", "in_progress", "done", "unknown"]);
        DatabaseEnums.Values<StatusRole>().ShouldBe(["in_work", "waiting", "not_counted"]);
        DatabaseEnums.Values<RoleSource>().ShouldBe(["auto", "confirmed"]);
        DatabaseEnums.Values<ProjectRole>().ShouldBe(["developer", "team_lead"]);
    }

    [Fact]
    public void EnumConversion_RoundTripsEveryValue()
    {
        foreach (var role in Enum.GetValues<ProjectRole>())
        {
            DatabaseEnums.FromDatabase<ProjectRole>(DatabaseEnums.ToDatabase(role)).ShouldBe(role);
        }

        Should.Throw<InvalidOperationException>(() => DatabaseEnums.FromDatabase<ProjectRole>("owner"));
    }

    [GeneratedRegex("'([^']*)'")]
    private static partial Regex QuotedValue();
}
