using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>
/// The migrations on a database that has data (every other schema test starts from an empty one, which hides a whole class of failures: a
/// <c>DELETE</c> followed by an <c>ALTER TABLE</c> of the same table in one transaction fails with SQLSTATE 55006 "pending trigger events" as soon as a
/// deferred foreign key has something to check). A database as it was after <c>P07_Predictions</c> (the last one before plan 13), with rows in
/// every table plan 13 and plan 14 delete from or change, is migrated to the latest migration; then what is left is checked.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public class MigrationWithDataTests : IDisposable
{
    private static readonly Guid User = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Connection = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid Project = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid Person = Guid.Parse("00000000-0000-0000-0000-0000000000d1");
    private static readonly Guid StatusWork = Guid.Parse("00000000-0000-0000-0000-0000000000e1");
    private static readonly Guid StatusDone = Guid.Parse("00000000-0000-0000-0000-0000000000e2");
    private static readonly Guid IssueEligible = Guid.Parse("00000000-0000-0000-0000-0000000000f1");
    private static readonly Guid IssueOpen = Guid.Parse("00000000-0000-0000-0000-0000000000f2");
    private static readonly Guid Prediction = Guid.Parse("00000000-0000-0000-0000-000000000011");

    private readonly PostgresFixture _postgres;

    public MigrationWithDataTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<long> CountAsync(string connectionString, string table)
        => await Sql.ScalarAsync<long>(connectionString, $"SELECT count(*) FROM {table}");

    private static async Task<bool> TableExistsAsync(string connectionString, string table)
        => await Sql.ScalarAsync<bool>(connectionString, "SELECT to_regclass(@name) IS NOT NULL", ("name", "planner." + table));

    // The database as it was after P07: identity, a connection, a project (with the settings of the old engine), people, statuses, issues with
    // their snapshots, history and timeline, a forecast with an analog, a run and an audit entry.
    private static async Task SeedAsync(string cs)
    {
        await Sql.ExecuteAsync(
            cs,
            """
            INSERT INTO identity.asp_net_users (id, display_name, created_at, is_active, access_failed_count, email_confirmed, lockout_enabled, phone_number_confirmed, two_factor_enabled)
            VALUES (@user, 'Ann', now(), true, 0, false, false, false, false);

            INSERT INTO planner.tracker_connection (id, owner_user_id, tracker_type, display_name, base_url, auth_mode, encrypted_credentials, status, created_at, updated_at)
            VALUES (@connection, @user, 'fake', 'Demo', 'https://demo.fake.local', 'none', '', 'active', now(), now());

            INSERT INTO planner.project (id, connection_id, external_id, external_key, name, created_at, updated_at, forecast_parameters, eligibility_settings, complexity_mapping, work_calendar)
            VALUES (@project, @connection, '10000', 'DEMO', 'Demo project', now(), now(),
                    '{"tauDays": 30, "k": 7, "nMin": 20, "kMinGroup": 4}'::jsonb,
                    '{"minActiveMinutes": 20, "excludedResolutions": ["Won''t Do"]}'::jsonb,
                    '{"source": "auto", "builtAt": null, "rules": []}'::jsonb,
                    '{}'::jsonb);

            UPDATE planner.project SET last_full_sync_at = now(), sync_watermark = now() WHERE id = @project;

            INSERT INTO planner.project_member (project_id, user_id, role, added_at) VALUES (@project, @user, 'team_lead', now());
            INSERT INTO planner.tracker_person (id, connection_id, external_account_id, created_at) VALUES (@person, @connection, 'acc-1', now());

            INSERT INTO planner.project_status (id, project_id, external_status_id, name, tracker_category, first_seen_at)
            VALUES (@statusWork, @project, '3', 'In Progress', 'in_progress', now()), (@statusDone, @project, '6', 'Done', 'done', now());

            INSERT INTO planner.issue (id, project_id, external_id, external_key, issue_type, summary, created_ext_at, completed_at, resolution, final_status_id,
                                       original_estimate_minutes, story_points, time_spent_minutes, primary_person_id, active_minutes, episodes, reopened,
                                       active_time_mapping_version, is_eligible, ineligible_reason, snapshot_quality, external_updated_at, last_synced_at, url)
            VALUES (@eligible, @project, '10001', 'DEMO-1', 'story', 'Export reports', now() - interval '10 days', now() - interval '2 days', 'Done', @statusDone,
                    120, 3, 100, @person, 120, 1, false, 1, true, NULL, 'reliable', now(), now(), 'https://demo.fake.local/browse/DEMO-1'),
                   (@open, @project, '10002', 'DEMO-2', 'bug', 'Login fails', now() - interval '3 days', NULL, NULL, @statusWork,
                    NULL, 1, NULL, NULL, NULL, NULL, false, NULL, false, 'not_completed', 'unknown', now(), now(), 'https://demo.fake.local/browse/DEMO-2');

            INSERT INTO planner.issue_features (issue_id, feature_version, issue_type, components, labels, summary, description_plain, tokens, story_points, complexity, complexity_mapping_version, built_at)
            VALUES (@eligible, 1, 'story', '{export}', '{csv}', 'Export reports', 'Large files', '{export,reports}', 3, 4, 1, now());

            INSERT INTO planner.issue_raw_history (issue_id, payload, source_version, fetched_at) VALUES (@eligible, '{"changes": []}', 'fake-1', now());

            INSERT INTO planner.status_interval (id, issue_id, seq, project_status_id, start_at, end_at, person_id)
            VALUES (gen_random_uuid(), @eligible, 1, @statusWork, now() - interval '9 days', now() - interval '2 days', @person),
                   (gen_random_uuid(), @eligible, 2, @statusDone, now() - interval '2 days', NULL, NULL);

            INSERT INTO planner.prediction (id, project_id, created_by_user_id, created_at, updated_at, revision, title, components, labels, as_of, status, p15_minutes, p50_minutes, p85_minutes,
                source, confidence, effective_analog_count, usable_issue_count, calibrated, engine, model_version, parameters, params_hash, index_version, complexity, z,
                linked_external_key, linked_issue_id, actual_active_minutes, actual_filled_at)
            VALUES (@prediction, @project, @user, now(), now(), 1, 'A forecast of the earlier engine', '{}', '{}', now(), 'ok', 100, 200, 300,
                'simple', 'high', 9.97, 12, false, 'simple', 'simple-1.0', '{"k": 10}'::jsonb, 'hash', 1, 5, 0.3,
                'DEMO-1', @eligible, 100, now());

            INSERT INTO planner.prediction_analog (prediction_id, analog_issue_id, kind, rank, distance, similarity, weight, active_minutes, completed_at)
            VALUES (@prediction, @eligible, 'analog', 1, 0.1, 0.9, 1.0, 120, now() - interval '2 days');

            INSERT INTO planner.sync_run (id, project_id, kind, status, created_at) VALUES (gen_random_uuid(), @project, 'full', 'succeeded', now());
            INSERT INTO planner.audit_log (at, action, target_type, project_id) VALUES (now(), 'project.created', 'project', @project);
            """,
            ("user", User), ("connection", Connection), ("project", Project), ("person", Person), ("statusWork", StatusWork), ("statusDone", StatusDone),
            ("eligible", IssueEligible), ("open", IssueOpen), ("prediction", Prediction));
    }

    [DockerFact]
    public async Task TheMigrations_OnADatabaseWithData_Apply_AndLeaveWhatThePlansSayTheyLeave()
    {
        var cs = await _postgres.CreateDatabaseAsync();
        await Sql.ExecuteAsync(cs, "DROP SCHEMA planner CASCADE; DROP SCHEMA identity CASCADE;");
        await using var db = PostgresFixture.CreateContext(cs);
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var beforeP13 = migrations[migrations.FindIndex(name => name.EndsWith("_P13_TargetTime", StringComparison.Ordinal)) - 1];
        await migrator.MigrateAsync(beforeP13, Ct);
        await SeedAsync(cs);

        // The data is really there, so that a later zero means "deleted" and not "never inserted".
        (await CountAsync(cs, "planner.issue")).ShouldBe(2);
        (await CountAsync(cs, "planner.status_interval")).ShouldBe(2);
        (await CountAsync(cs, "planner.prediction_analog")).ShouldBe(1);
        var indexBefore = await Sql.ScalarAsync<int>(cs, "SELECT index_version FROM planner.project WHERE id = @id", ("id", Project));

        // All the rest, up to the latest one: this is what the application does at its start.
        await migrator.MigrateAsync(null, Ct);

        (await db.Database.GetPendingMigrationsAsync(Ct)).ShouldBeEmpty();

        // Plan 13 (ADR 0014): what was derived from the old active time is deleted; the next full import brings it again.
        (await CountAsync(cs, "planner.issue")).ShouldBe(0, "the issues are deleted: their values were derived from the statuses");
        (await CountAsync(cs, "planner.issue_features")).ShouldBe(0);
        (await CountAsync(cs, "planner.prediction")).ShouldBe(0, "the forecasts of the earlier engines are deleted");
        (await CountAsync(cs, "planner.prediction_analog")).ShouldBe(0);
        (await TableExistsAsync(cs, "status_interval")).ShouldBeFalse();
        (await TableExistsAsync(cs, "issue_raw_history")).ShouldBeFalse();
        (await TableExistsAsync(cs, "project_status")).ShouldBeFalse();

        // What is not derived stays.
        (await CountAsync(cs, "identity.asp_net_users")).ShouldBe(1);
        (await CountAsync(cs, "planner.tracker_connection")).ShouldBe(1);
        (await CountAsync(cs, "planner.project")).ShouldBe(1);
        (await CountAsync(cs, "planner.project_member")).ShouldBe(1);
        (await CountAsync(cs, "planner.tracker_person")).ShouldBe(1);
        (await CountAsync(cs, "planner.sync_run")).ShouldBe(1);
        (await CountAsync(cs, "planner.audit_log")).ShouldBe(1);

        // The project: its sync state is reset (so that the next sync is a full one), its settings are converted, its versions are raised.
        (await Sql.ScalarAsync<bool>(cs, "SELECT last_full_sync_at IS NULL AND sync_watermark IS NULL FROM planner.project WHERE id = @id", ("id", Project))).ShouldBeTrue();
        (await Sql.ScalarAsync<int>(cs, "SELECT index_version FROM planner.project WHERE id = @id", ("id", Project))).ShouldBe(indexBefore + 2, "P13 and P14 raise it once each");
        (await Sql.ScalarAsync<int>(cs, "SELECT work_day_minutes FROM planner.project WHERE id = @id", ("id", Project))).ShouldBe(480);
        var eligibility = await Sql.ScalarAsync<string>(cs, "SELECT eligibility_settings::text FROM planner.project WHERE id = @id", ("id", Project));
        JsonAssert.Equivalent("""{ "minTargetMinutes": 20, "excludedResolutions": ["Won't Do"] }""", eligibility!);
        var parameters = await Sql.ScalarAsync<string>(cs, "SELECT forecast_parameters::text FROM planner.project WHERE id = @id", ("id", Project));
        parameters!.ShouldContain("\"kMinGroup\": 4", Case.Sensitive, "the privacy threshold the team lead set stays");
        parameters!.ShouldContain("\"alphaText\"", Case.Sensitive, "the parameters of the earlier engine are replaced by the defaults of the cluster engine");

        // The database is ready for work: a new issue is accepted and read back through the model, and the project loads.
        var world = new IssueWorld(cs, Project, Connection, Person, Person);
        await world.SaveNewIssueAsync();
        await using var reading = world.OpenContext();
        (await reading.Issues.CountAsync(Ct)).ShouldBe(1);
        (await reading.Projects.SingleAsync(Ct)).ExternalKey.ShouldBe("DEMO");
    }
}
