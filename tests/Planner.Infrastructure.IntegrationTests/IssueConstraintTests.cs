using System.Text.RegularExpressions;
using Planner.Domain.Issues;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Conversions;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>CHECK constraints and keys of the issue tables, exercised with direct SQL (the aggregate would not let these values in).</summary>
[Collection(PostgresCollectionDefinition.Name)]
public partial class IssueConstraintTests(PostgresFixture postgres)
{
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";

    private async Task<IssueWorld> SeedAsync()
    {
        var world = await IssueWorld.CreateAsync(postgres);
        await world.SaveNewIssueAsync();
        return world;
    }

    public static TheoryData<string, string> Violations() => new()
    {
        { "UPDATE planner.issue SET active_minutes = -1", "active_minutes below zero" },
        { "UPDATE planner.issue SET is_eligible = true, completed_at = NULL", "eligible without completed_at" },
        { "UPDATE planner.issue SET is_eligible = true, active_minutes = NULL", "eligible without active_minutes" },
        { "UPDATE planner.issue SET is_eligible = false, ineligible_reason = NULL", "not eligible without a reason" },
        { "UPDATE planner.issue SET ineligible_reason = 'bogus'", "unknown ineligible_reason" },
        { "UPDATE planner.issue SET ineligible_reason = 'NotCompleted'", "pascal-case ineligible_reason" },
        { "UPDATE planner.issue SET snapshot_quality = 'bogus'", "unknown snapshot_quality" },
        { "UPDATE planner.issue_features SET complexity = 0", "complexity 0" },
        { "UPDATE planner.issue_features SET complexity = 11", "complexity 11" },
        { "UPDATE planner.status_interval SET end_at = start_at WHERE seq = 0", "end_at equal to start_at" },
        { "UPDATE planner.status_interval SET end_at = start_at - interval '1 minute' WHERE seq = 0", "end_at before start_at" },
    };

    [DockerTheory]
    [MemberData(nameof(Violations))]
    public async Task Check_RejectsAViolation(string sql, string description)
    {
        var world = await SeedAsync();

        (await Sql.SqlStateOfAsync(world.ConnectionString, sql)).ShouldBe(CheckViolation, description);
    }

    public static TheoryData<string, string> ValidChanges() => new()
    {
        { "UPDATE planner.issue SET active_minutes = 0", "zero active minutes" },
        { "UPDATE planner.issue SET is_eligible = false, ineligible_reason = 'no_in_work_time'", "a reason for a non-eligible issue" },
        { "UPDATE planner.issue SET is_eligible = false, ineligible_reason = 'below_min_threshold', completed_at = NULL, active_minutes = NULL", "no facts for a non-eligible issue" },
        { "UPDATE planner.issue SET snapshot_quality = 'reconstructed'", "reconstructed snapshot" },
        { "UPDATE planner.issue_features SET complexity = 1", "complexity 1" },
        { "UPDATE planner.issue_features SET complexity = 10", "complexity 10" },
        { "UPDATE planner.issue_features SET complexity = NULL", "unknown complexity" },
        { "UPDATE planner.status_interval SET end_at = NULL WHERE seq = 4", "open last interval" },
    };

    [DockerTheory]
    [MemberData(nameof(ValidChanges))]
    public async Task Check_AcceptsAValidValue(string sql, string description)
    {
        var world = await SeedAsync();

        (await Sql.SqlStateOfAsync(world.ConnectionString, sql)).ShouldBeNull(description);
    }

    [DockerFact]
    public async Task IneligibleReason_AllowsExactlyTheValuesOfTheEnum()
    {
        var world = await SeedAsync();

        var definition = await Sql.ScalarAsync<string>(world.ConnectionString, ConstraintDefinitionSql, ("table", "issue"), ("name", "ck_issue_ineligible_reason"));

        definition.ShouldNotBeNull();
        QuotedValue().Matches(definition).Select(match => match.Groups[1].Value).Order()
            .ShouldBe(DatabaseEnums.Values<IneligibleReason>().Order());
        DatabaseEnums.Values<IneligibleReason>().ShouldBe(
            ["not_completed", "no_history", "no_in_work_time", "below_min_threshold", "excluded_resolution", "snapshot_inconsistent"]);
    }

    [DockerFact]
    public async Task SnapshotQuality_AllowsExactlyTheValuesOfTheEnum()
    {
        var world = await SeedAsync();

        var definition = await Sql.ScalarAsync<string>(world.ConnectionString, ConstraintDefinitionSql, ("table", "issue"), ("name", "ck_issue_snapshot_quality"));

        definition.ShouldNotBeNull();
        QuotedValue().Matches(definition).Select(match => match.Groups[1].Value).Order()
            .ShouldBe(DatabaseEnums.Values<SnapshotQuality>().Order());
        DatabaseEnums.Values<SnapshotQuality>().ShouldBe(["reliable", "reconstructed", "inconsistent", "unknown"]);
    }

    [DockerFact]
    public async Task EveryIneligibleReasonAndSnapshotQuality_IsAccepted()
    {
        var world = await SeedAsync();

        foreach (var reason in DatabaseEnums.Values<IneligibleReason>())
        {
            (await Sql.SqlStateOfAsync(world.ConnectionString, $"UPDATE planner.issue SET is_eligible = false, ineligible_reason = '{reason}'")).ShouldBeNull(reason);
        }

        foreach (var quality in DatabaseEnums.Values<SnapshotQuality>())
        {
            (await Sql.SqlStateOfAsync(world.ConnectionString, $"UPDATE planner.issue SET snapshot_quality = '{quality}'")).ShouldBeNull(quality);
        }
    }

    [DockerFact]
    public async Task StatusReference_RefusesTheDeletionOfAUsedStatus_ButIsCheckedAtCommit()
    {
        var world = await SeedAsync();

        var flags = await Sql.ScalarAsync<string>(
            world.ConnectionString,
            "SELECT condeferrable::text || ':' || condeferred::text || ':' || confdeltype::text FROM pg_constraint WHERE conname = 'fk_status_interval_project_status_project_status_id'");

        // Deferrable and initially deferred; 'a' = NO ACTION (the status cannot be removed while an interval refers to it).
        flags.ShouldBe("true:true:a");
        (await Sql.SqlStateOfAsync(world.ConnectionString, "DELETE FROM planner.project_status WHERE id = @id", ("id", world.ToDo))).ShouldBe("23503");
    }

    [DockerFact]
    public async Task Issue_ProjectAndExternalId_AreUnique()
    {
        var world = await SeedAsync();

        var state = await Sql.SqlStateOfAsync(
            world.ConnectionString,
            """
            INSERT INTO planner.issue (id, project_id, external_id, external_key, issue_type, summary, description_plain, components, labels,
                created_ext_at, reopened, is_eligible, ineligible_reason, snapshot_quality, deleted_in_tracker, external_updated_at, last_synced_at, url)
            SELECT gen_random_uuid(), project_id, external_id, 'SCRUM-2', 'Bug', 's', '', '{}', '{}',
                created_ext_at, false, false, 'not_completed', 'unknown', false, external_updated_at, last_synced_at, 'u'
            FROM planner.issue
            """);

        state.ShouldBe(UniqueViolation);
    }

    [DockerFact]
    public async Task StatusInterval_IssueAndSeq_AreUnique()
    {
        var world = await SeedAsync();

        var state = await Sql.SqlStateOfAsync(
            world.ConnectionString,
            """
            INSERT INTO planner.status_interval (id, issue_id, seq, project_status_id, start_at)
            SELECT gen_random_uuid(), issue_id, seq, project_status_id, start_at + interval '1 year' FROM planner.status_interval WHERE seq = 0
            """);

        state.ShouldBe(UniqueViolation);
    }

    [DockerFact]
    public async Task IssueFeatures_AreOnePerIssue()
    {
        var world = await SeedAsync();

        var state = await Sql.SqlStateOfAsync(
            world.ConnectionString,
            """
            INSERT INTO planner.issue_features (issue_id, feature_version, issue_type, components, labels, summary, description_plain, tokens, complexity_mapping_version, built_at)
            SELECT issue_id, feature_version, issue_type, components, labels, summary, description_plain, tokens, complexity_mapping_version, built_at FROM planner.issue_features
            """);

        state.ShouldBe(UniqueViolation);
    }

    [DockerFact]
    public async Task ColumnDefaults_FollowTheDatabaseDocument()
    {
        var world = await SeedAsync();

        await Sql.ExecuteAsync(
            world.ConnectionString,
            """
            INSERT INTO planner.issue (id, project_id, external_id, external_key, issue_type, summary, components, labels,
                created_ext_at, ineligible_reason, external_updated_at, last_synced_at, url)
            SELECT gen_random_uuid(), project_id, 'minimal', 'SCRUM-9', 'Bug', 's', '{}', '{}',
                created_ext_at, 'not_completed', external_updated_at, last_synced_at, 'u'
            FROM planner.issue LIMIT 1
            """);

        (await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT snapshot_quality FROM planner.issue WHERE external_id = 'minimal'")).ShouldBe("unknown");
        (await Sql.ScalarAsync<string>(world.ConnectionString, "SELECT description_plain FROM planner.issue WHERE external_id = 'minimal'")).ShouldBe(string.Empty);
        (await Sql.ScalarAsync<bool>(world.ConnectionString, "SELECT reopened FROM planner.issue WHERE external_id = 'minimal'")).ShouldBeFalse();
        (await Sql.ScalarAsync<bool>(world.ConnectionString, "SELECT is_eligible FROM planner.issue WHERE external_id = 'minimal'")).ShouldBeFalse();
        (await Sql.ScalarAsync<bool>(world.ConnectionString, "SELECT deleted_in_tracker FROM planner.issue WHERE external_id = 'minimal'")).ShouldBeFalse();
    }

    [DockerFact]
    public async Task ColumnTypes_FollowTheDatabaseDocument()
    {
        var world = await SeedAsync();

        var columns = await Sql.ColumnAsync(
            world.ConnectionString,
            """
            SELECT table_name || '.' || column_name || ':' || data_type
                || CASE WHEN numeric_precision IS NOT NULL AND data_type = 'numeric' THEN '(' || numeric_precision || ',' || numeric_scale || ')' ELSE '' END
                || ':' || is_nullable
            FROM information_schema.columns
            WHERE table_schema = 'planner' AND table_name IN ('issue', 'issue_features', 'status_interval', 'issue_raw_history')
            """);

        columns.ShouldContain("issue.components:ARRAY:NO");
        columns.ShouldContain("issue.labels:ARRAY:NO");
        columns.ShouldContain("issue.story_points:numeric(7,2):YES");
        columns.ShouldContain("issue.episodes:smallint:YES");
        columns.ShouldContain("issue.active_minutes:integer:YES");
        columns.ShouldContain("issue.completed_at:timestamp with time zone:YES");
        columns.ShouldContain("issue.created_ext_at:timestamp with time zone:NO");
        columns.ShouldContain("issue.description_plain:text:NO");
        columns.ShouldContain("issue.is_eligible:boolean:NO");
        columns.ShouldContain("issue.snapshot_quality:text:NO");
        columns.ShouldContain("issue.url:text:NO");
        columns.ShouldContain("issue_features.tokens:ARRAY:NO");
        columns.ShouldContain("issue_features.story_points:numeric(7,2):YES");
        columns.ShouldContain("issue_features.complexity:smallint:YES");
        columns.ShouldContain("issue_features.complexity_mapping_version:integer:NO");
        columns.ShouldContain("issue_features.built_at:timestamp with time zone:NO");
        columns.ShouldContain("status_interval.seq:smallint:NO");
        columns.ShouldContain("status_interval.end_at:timestamp with time zone:YES");
        columns.ShouldContain("status_interval.person_id:uuid:YES");
        columns.ShouldContain("issue_raw_history.payload:jsonb:NO");
        columns.ShouldContain("issue_raw_history.source_version:text:NO");
        columns.ShouldContain("issue_raw_history.fetched_at:timestamp with time zone:NO");
    }

    private const string ConstraintDefinitionSql =
        "SELECT pg_get_constraintdef(c.oid) FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid JOIN pg_namespace n ON n.oid = t.relnamespace "
        + "WHERE n.nspname = 'planner' AND t.relname = @table AND c.conname = @name";

    [GeneratedRegex("'([^']*)'")]
    private static partial Regex QuotedValue();
}
