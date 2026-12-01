using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>Migrations <c>P07_Predictions</c> and <c>P14_ClusterForecast</c> against docs/DATABASE.md 4.11 and 4.12: they apply, the constraints and indexes are there, the keys behave.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public class PredictionSchemaTests : IDisposable
{
    private const string CheckViolation = "23514";
    private const string ForeignKeyViolation = "23503";

    private readonly PostgresFixture _postgres;

    public PredictionSchemaTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private async Task<PredictionWorld> SeedAsync()
    {
        var world = await PredictionWorld.CreateAsync(_postgres);
        await world.SaveNewPredictionAsync();
        return world;
    }

    [DockerFact]
    public async Task Migration_IsAppliedAfterTheEarlierOnes_AndTheModelMatchesIt()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        var applied = (await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken)).ToList();

        applied.Count(name => name.EndsWith("_P02_Initial", StringComparison.Ordinal)).ShouldBe(1);
        applied.FindIndex(name => name.EndsWith("_P06_Sync", StringComparison.Ordinal))
            .ShouldBeLessThan(applied.FindIndex(name => name.EndsWith("_P07_Predictions", StringComparison.Ordinal)));
        db.Database.HasPendingModelChanges().ShouldBeFalse();
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'planner' AND table_name IN ('prediction', 'prediction_analog')"))
            .ShouldBe(2L);
    }

    public static TheoryData<string, string> Violations() => new()
    {
        { "UPDATE planner.prediction SET p50_minutes = NULL", "status ok without a median" },
        { "UPDATE planner.prediction SET status = 'abstained'", "abstained without a reason (and with a median)" },
        { "UPDATE planner.prediction SET abstain_reason = 'too_few_issues'", "a reason for an ok forecast" },
        { "UPDATE planner.prediction SET p15_minutes = p50_minutes + 1", "p15 above p50" },
        { "UPDATE planner.prediction SET p85_minutes = p50_minutes - 1", "p85 below p50" },
        { "UPDATE planner.prediction SET cluster_size = 0", "an empty cluster" },
        { "UPDATE planner.prediction SET cluster_similarity = -0.01", "cluster similarity below 0" },
        { "UPDATE planner.prediction SET cluster_similarity = 1.01", "cluster similarity above 1" },
        { "UPDATE planner.prediction SET text_mode = 'bogus'", "unknown text mode" },
        { "UPDATE planner.prediction SET text_mode = 'Claude'", "pascal-case text mode" },
        { "UPDATE planner.prediction SET text_fallback = 'bogus'", "unknown fallback reason" },
        { "UPDATE planner.prediction SET engine = 'methodA'", "an engine of the abandoned plan" },
        { "UPDATE planner.prediction SET source = 'method_a'", "a source of the abandoned plan" },
        { "UPDATE planner.prediction SET abstain_reason = 'bogus', status = 'abstained', p15_minutes = NULL, p50_minutes = NULL, p85_minutes = NULL, sample_minutes = NULL", "unknown refusal reason" },
        { "UPDATE planner.prediction SET user_estimate_minutes = 0", "estimate 0" },
        { "UPDATE planner.prediction SET user_estimate_minutes = -5", "negative estimate" },
        { "UPDATE planner.prediction SET risk_exceed_probability = -0.01", "probability below 0" },
        { "UPDATE planner.prediction SET risk_exceed_probability = 1.01", "probability above 1" },
        { "UPDATE planner.prediction SET source = 'bogus'", "unknown source" },
        { "UPDATE planner.prediction SET confidence = 'bogus'", "unknown confidence" },
        { "UPDATE planner.prediction SET risk_level = 'bogus'", "unknown risk level" },
        { "UPDATE planner.prediction SET engine = 'bogus'", "unknown engine" },
        { "UPDATE planner.prediction SET status = 'bogus'", "unknown status" },
        { "UPDATE planner.prediction SET revision = 0", "revision 0" },
        { "UPDATE planner.prediction_analog SET exclusion_reason = 'bogus'", "unknown exclusion reason" },
        { "UPDATE planner.prediction_analog SET kind = 'bogus'", "unknown kind" },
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
        { "UPDATE planner.prediction SET engine = 'simple', source = 'simple'", "a forecast of the earlier engine stays valid" },
        { "UPDATE planner.prediction SET text_mode = 'claude', text_fallback = 'index_incomplete', concepts = ARRAY['payment', 'refund']", "the mode claude with its concepts" },
        { "UPDATE planner.prediction SET cluster_similarity = 1, cluster_size = 1", "the edges of the cluster columns" },
        { "UPDATE planner.prediction_analog SET why_similar = NULL", "an analog without the cosines of the blocks" },
        { "UPDATE planner.prediction SET risk_exceed_probability = 0", "probability 0" },
        { "UPDATE planner.prediction SET risk_exceed_probability = 1", "probability 1" },
        { "UPDATE planner.prediction SET user_estimate_minutes = NULL, risk_exceed_probability = NULL, risk_level = NULL", "no estimate, no risk" },
        { "UPDATE planner.prediction_analog SET exclusion_reason = 'other_technology', excluded_by_user = true", "an exclusion" },
    };

    [DockerTheory]
    [MemberData(nameof(ValidChanges))]
    public async Task Check_AcceptsAValidChange(string sql, string description)
    {
        var world = await SeedAsync();

        (await Sql.SqlStateOfAsync(world.ConnectionString, sql)).ShouldBeNull(description);
    }

    [DockerFact]
    public async Task Abstained_WithAReasonAndNoPercentiles_IsAccepted()
    {
        var world = await SeedAsync();

        var state = await Sql.SqlStateOfAsync(
            world.ConnectionString,
            // A refusal has no sample either (plan 16, ck_prediction_sample_minutes).
            "UPDATE planner.prediction SET status = 'abstained', abstain_reason = 'too_few_issues', p15_minutes = NULL, p50_minutes = NULL, p85_minutes = NULL, sample_minutes = NULL");

        state.ShouldBeNull();
    }

    [DockerTheory]
    [InlineData("ix_prediction_user_created", "(created_by_user_id, created_at DESC)", null)]
    [InlineData("ix_prediction_project_created", "(project_id, created_at DESC)", null)]
    [InlineData("ix_prediction_linked_external_key", "(linked_external_key)", "linked_external_key IS NOT NULL")]
    [InlineData("ix_prediction_linked_issue", "(linked_issue_id)", "linked_issue_id IS NOT NULL")]
    [InlineData("ix_prediction_project_with_actual", "(project_id)", "actual_effort_minutes IS NOT NULL")]
    [InlineData("ix_prediction_analog_analog_issue_id", "(analog_issue_id)", null)]
    public async Task Index_ExistsWithItsColumns_AndPredicate(string name, string columns, string? predicate)
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        var definition = await Sql.ScalarAsync<string>(connectionString, "SELECT indexdef FROM pg_indexes WHERE schemaname = 'planner' AND indexname = @name", ("name", name));

        definition.ShouldNotBeNull($"index {name} is missing");
        definition.ShouldContain(columns);
        if (predicate is null)
        {
            definition.ShouldNotContain("WHERE");
        }
        else
        {
            definition.ShouldContain("WHERE");
            definition.ShouldContain(predicate);
        }
    }

    [DockerFact]
    public async Task ColumnsAndTypes_FollowTheDocument()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        var columns = await Sql.ColumnAsync(
            connectionString,
            "SELECT column_name || ':' || data_type || ':' || is_nullable FROM information_schema.columns WHERE table_schema = 'planner' AND table_name = 'prediction' ORDER BY column_name");

        columns.ShouldContain("p15_minutes:integer:YES");
        columns.ShouldContain("p50_minutes:integer:YES");
        columns.ShouldContain("p85_minutes:integer:YES");
        columns.ShouldContain("components:ARRAY:NO");
        columns.ShouldContain("parameters:jsonb:NO");
        columns.ShouldContain("previous_result:jsonb:YES");
        columns.ShouldContain("analog_count:integer:NO");
        columns.ShouldContain("cluster_size:integer:YES");
        columns.ShouldContain("cluster_similarity:double precision:YES");
        columns.ShouldContain("cluster_merged:boolean:YES");
        columns.ShouldContain("text_mode:text:YES");
        columns.ShouldContain("text_fallback:text:YES");
        columns.ShouldContain("concepts:ARRAY:YES");
        columns.ShouldContain("actual_effort_minutes:integer:YES");

        // What the cluster method does not have any more.
        foreach (var gone in new[] { "complexity", "z", "calibrated", "calibration_q_hat", "calibration_sample_size", "breakdown", "effective_analog_count", "usable_issue_count" })
        {
            columns.ShouldNotContain(column => column.StartsWith(gone + ":", StringComparison.Ordinal), $"{gone} must be gone");
        }
        columns.ShouldContain("as_of:timestamp with time zone:NO");
    }

    [DockerFact]
    public async Task DeletingTheProject_RemovesItsForecastsAndTheirAnalogs()
    {
        var world = await SeedAsync();
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.prediction_analog")).ShouldBeGreaterThan(0L);

        await Sql.ExecuteAsync(world.ConnectionString, "DELETE FROM planner.project WHERE id = @id", ("id", world.World.ProjectId));

        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.prediction")).ShouldBe(0L);
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.prediction_analog")).ShouldBe(0L);
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.issue")).ShouldBe(0L);
    }

    [DockerFact]
    public async Task DeletingAnIssueThatIsAnAnalog_IsRefused()
    {
        var world = await SeedAsync();
        var analog = await Sql.ScalarAsync<Guid>(world.ConnectionString, "SELECT analog_issue_id FROM planner.prediction_analog LIMIT 1");

        var state = await Sql.SqlStateOfAsync(world.ConnectionString, "DELETE FROM planner.issue WHERE id = @id", ("id", analog));

        state.ShouldBe(ForeignKeyViolation);
    }

    [DockerFact]
    public async Task DeletingTheAuthor_LeavesTheForecastWithoutAnAuthor()
    {
        var world = await SeedAsync();

        var state = await Sql.SqlStateOfAsync(world.ConnectionString, "DELETE FROM identity.asp_net_users WHERE id = @id", ("id", world.AuthorId));

        state.ShouldBeNull();
        (await Sql.ScalarAsync<long>(world.ConnectionString, "SELECT count(*) FROM planner.prediction WHERE created_by_user_id IS NULL")).ShouldBe(1L);
    }

    [DockerFact]
    public async Task AnalogKey_IsThePredictionAndTheIssue()
    {
        var world = await SeedAsync();

        var state = await Sql.SqlStateOfAsync(
            world.ConnectionString,
            "INSERT INTO planner.prediction_analog (prediction_id, analog_issue_id, rank, similarity, target_minutes, completed_at) SELECT prediction_id, analog_issue_id, 99, 0.5, 1, now() FROM planner.prediction_analog LIMIT 1");

        state.ShouldBe("23505");
    }

    [DockerFact]
    public async Task AnalogColumns_AreThoseOfTheClusterMethod()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        var columns = await Sql.ColumnAsync(
            connectionString,
            "SELECT column_name FROM information_schema.columns WHERE table_schema = 'planner' AND table_name = 'prediction_analog' ORDER BY column_name");

        columns.ShouldContain("similarity");
        columns.ShouldContain("why_similar");
        foreach (var gone in new[] { "distance", "weight", "weight_hint", "contribution" })
        {
            columns.ShouldNotContain(gone);
        }
    }

    [DockerFact]
    public async Task IssueFeatures_HaveTheColumnsOfTheConcepts()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();

        var columns = await Sql.ColumnAsync(
            connectionString,
            "SELECT column_name || ':' || data_type || ':' || is_nullable FROM information_schema.columns WHERE table_schema = 'planner' AND table_name = 'issue_features' ORDER BY column_name");

        columns.ShouldContain("concepts:ARRAY:YES");
        columns.ShouldContain("concepts_version:text:YES");
        columns.ShouldContain("concepts_built_at:timestamp with time zone:YES");
    }

    [DockerFact]
    public async Task TheMigration_ResetsTheParametersOfEveryProject_KeepsThePrivacyThreshold_RaisesTheIndexVersion_AndKeepsTheSavedForecasts()
    {
        // A database as it was before plan 14: migrated up to P13, with a project, and a forecast of the earlier engine in it.
        var connectionString = await _postgres.CreateDatabaseAsync();
        await Sql.ExecuteAsync(connectionString, "DROP SCHEMA planner CASCADE; DROP SCHEMA identity CASCADE;");
        await using var db = PostgresFixture.CreateContext(connectionString);
        var migrator = db.GetService<IMigrator>();
        var previous = db.Database.GetMigrations().Single(name => name.EndsWith("_P13_TargetTime", StringComparison.Ordinal));
        await migrator.MigrateAsync(previous, TestContext.Current.CancellationToken);

        // The connection and the project are inserted with SQL: the model of today has columns this schema does not have yet (plans 15 and 18).
        var owner = await TestData.AddUserAsync(db);
        var connection = Guid.NewGuid();
        await Sql.ExecuteAsync(
            connectionString,
            """
            INSERT INTO planner.tracker_connection (id, owner_user_id, tracker_type, display_name, base_url, auth_mode, encrypted_credentials, status, created_at, updated_at)
            VALUES (@id, @owner, 'jira', 'Acme', 'https://scrum.atlassian.net', 'api_token', 'protected', 'active', now(), now())
            """,
            ("id", connection), ("owner", owner));
        var projectId = Guid.NewGuid();
        await Sql.ExecuteAsync(
            connectionString,
            """
            INSERT INTO planner.project (id, connection_id, external_id, external_key, name, created_at, updated_at, forecast_parameters, eligibility_settings, complexity_mapping, work_day_minutes)
            VALUES (@id, @connection, '10000', 'SCRUM', 'Scrum project', now(), now(), '{"tauDays": 30, "k": 7, "nMin": 20, "kMinGroup": 6}'::jsonb,
                    '{"minTargetMinutes": 10, "excludedResolutions": []}'::jsonb, '{"source": "auto", "builtAt": null, "rules": []}'::jsonb, 480)
            """,
            ("id", projectId), ("connection", connection));
        var author = await TestData.AddUserAsync(db);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await Sql.ExecuteAsync(
            connectionString,
            """
            INSERT INTO planner.prediction (id, project_id, created_by_user_id, created_at, updated_at, revision, title, components, labels, as_of, status, p15_minutes, p50_minutes, p85_minutes,
                source, confidence, effective_analog_count, usable_issue_count, calibrated, engine, model_version, parameters, params_hash, index_version, complexity, z)
            VALUES (gen_random_uuid(), @project, @author, now(), now(), 1, 'A forecast of the earlier engine', '{}', '{}', now(), 'ok', 100, 200, 300,
                'simple', 'high', 9.97, 12, false, 'simple', 'simple-1.0', '{"k": 10, "omega": {"text": 2}}'::jsonb, 'hash', 1, 5, 0.3)
            """,
            ("project", projectId), ("author", author));
        var indexBefore = await Sql.ScalarAsync<int>(connectionString, "SELECT index_version FROM planner.project WHERE id = @id", ("id", projectId));

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        var json = await Sql.ScalarAsync<string>(connectionString, "SELECT forecast_parameters::text FROM planner.project WHERE id = @id", ("id", projectId));
        JsonAssert.Equivalent(
            """
            { "alphaText": 0.6, "alphaLabels": 0.2, "alphaArea": 0.2, "nMin": 5, "sMin": 0.2, "wMax": 10, "epsBorder": 0.05, "nCl": 10, "analogsShown": 10,
              "riskMediumFrom": 0.3, "riskHighFrom": 0.6, "trustHighN": 15, "trustHighRatio": 3, "trustMediumN": 8, "trustMediumRatio": 5,
              "textMode": "words", "seed": 42, "kMinGroup": 6 }
            """,
            json!);
        (await Sql.ScalarAsync<int>(connectionString, "SELECT index_version FROM planner.project WHERE id = @id", ("id", projectId))).ShouldBe(indexBefore + 1);

        // No row is lost: the forecast is still there, read as a forecast of the earlier engine.
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.prediction")).ShouldBe(1L);
        (await Sql.ScalarAsync<string>(connectionString, "SELECT engine FROM planner.prediction")).ShouldBe("simple");
        (await Sql.ScalarAsync<int>(connectionString, "SELECT analog_count FROM planner.prediction")).ShouldBe(10, "the effective count 9.97, rounded");
        (await Sql.ScalarAsync<string?>(connectionString, "SELECT text_mode FROM planner.prediction")).ShouldBeNull();

        // And it reads and maps: the new fields are empty, the keys of the earlier engine in its parameters are ignored.
        await using var after = PostgresFixture.CreateContext(connectionString);
        var prediction = await after.Predictions.AsNoTracking().Include(p => p.Analogs).SingleAsync(TestContext.Current.CancellationToken);
        var dto = ForecastDtoMapper.Map(prediction, new Dictionary<Guid, IssueDisplay>());

        dto.Source.ShouldBe(ForecastSource.Simple);
        dto.Model.ShouldBe(new ForecastModelDto("simple", "simple-1.0"));
        dto.P50Minutes.ShouldBe(200);
        dto.AnalogCount.ShouldBe(10);
        dto.Cluster.ShouldBeNull();
        dto.TextMode.ShouldBeNull();
        prediction.Parameters.ShouldBe(ForecastParameters.Default);
        prediction.Concepts.ShouldBeNull();
    }
}
