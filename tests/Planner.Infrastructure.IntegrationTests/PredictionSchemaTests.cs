using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>Migration <c>P07_Predictions</c> against docs/DATABASE.md 4.11 and 4.12: it applies, its constraints and indexes are there, its keys behave.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public class PredictionSchemaTests(PostgresFixture postgres) : IDisposable
{
    private const string CheckViolation = "23514";
    private const string ForeignKeyViolation = "23503";

    public void Dispose()
    {
        NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private async Task<PredictionWorld> SeedAsync()
    {
        var world = await PredictionWorld.CreateAsync(postgres);
        await world.SaveNewPredictionAsync();
        return world;
    }

    [DockerFact]
    public async Task Migration_IsAppliedAfterTheEarlierOnes_AndTheModelMatchesIt()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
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
        { "UPDATE planner.prediction SET complexity = 0", "complexity 0" },
        { "UPDATE planner.prediction SET complexity = 11", "complexity 11" },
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
        { "UPDATE planner.prediction_analog SET weight_hint = 'bogus'", "unknown weight hint" },
        { "UPDATE planner.prediction_analog SET weight_hint = 'More'", "pascal-case weight hint" },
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
        { "UPDATE planner.prediction SET engine = 'methodA', source = 'method_a'", "values the real engine of a later plan will use" },
        { "UPDATE planner.prediction SET complexity = 1", "complexity 1" },
        { "UPDATE planner.prediction SET complexity = 10", "complexity 10" },
        { "UPDATE planner.prediction SET risk_exceed_probability = 0", "probability 0" },
        { "UPDATE planner.prediction SET risk_exceed_probability = 1", "probability 1" },
        { "UPDATE planner.prediction SET user_estimate_minutes = NULL, risk_exceed_probability = NULL, risk_level = NULL", "no estimate, no risk" },
        { "UPDATE planner.prediction_analog SET exclusion_reason = 'other_technology', excluded_by_user = true, weight = 0", "an exclusion" },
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
            "UPDATE planner.prediction SET status = 'abstained', abstain_reason = 'too_few_issues', p15_minutes = NULL, p50_minutes = NULL, p85_minutes = NULL");

        state.ShouldBeNull();
    }

    [DockerTheory]
    [InlineData("ix_prediction_user_created", "(created_by_user_id, created_at DESC)", null)]
    [InlineData("ix_prediction_project_created", "(project_id, created_at DESC)", null)]
    [InlineData("ix_prediction_linked_external_key", "(linked_external_key)", "linked_external_key IS NOT NULL")]
    [InlineData("ix_prediction_linked_issue", "(linked_issue_id)", "linked_issue_id IS NOT NULL")]
    [InlineData("ix_prediction_project_with_actual", "(project_id)", "actual_active_minutes IS NOT NULL")]
    [InlineData("ix_prediction_analog_analog_issue_id", "(analog_issue_id)", null)]
    public async Task Index_ExistsWithItsColumns_AndPredicate(string name, string columns, string? predicate)
    {
        var connectionString = await postgres.CreateDatabaseAsync();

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
        var connectionString = await postgres.CreateDatabaseAsync();

        var columns = await Sql.ColumnAsync(
            connectionString,
            "SELECT column_name || ':' || data_type || ':' || is_nullable FROM information_schema.columns WHERE table_schema = 'planner' AND table_name = 'prediction' ORDER BY column_name");

        columns.ShouldContain("p15_minutes:integer:YES");
        columns.ShouldContain("p50_minutes:integer:YES");
        columns.ShouldContain("p85_minutes:integer:YES");
        columns.ShouldContain("components:ARRAY:NO");
        columns.ShouldContain("parameters:jsonb:NO");
        columns.ShouldContain("breakdown:jsonb:YES");
        columns.ShouldContain("previous_result:jsonb:YES");
        columns.ShouldContain("z:double precision:YES");
        columns.ShouldContain("usable_issue_count:integer:NO");
        columns.ShouldContain("calibrated:boolean:NO");
        columns.ShouldContain("actual_active_minutes:integer:YES");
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
            "INSERT INTO planner.prediction_analog (prediction_id, analog_issue_id, rank, distance, similarity, active_minutes, completed_at) SELECT prediction_id, analog_issue_id, 99, 0.5, 0.5, 1, now() FROM planner.prediction_analog LIMIT 1");

        state.ShouldBe("23505");
    }
}
