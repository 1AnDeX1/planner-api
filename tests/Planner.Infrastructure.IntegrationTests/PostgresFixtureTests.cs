namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class PostgresFixtureTests
{
    private readonly PostgresFixture _postgres;

    public PostgresFixtureTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    [Fact(Skip = DockerAvailability.SkipMessage, SkipUnless = nameof(DockerAvailability.IsAvailable), SkipType = typeof(DockerAvailability))]
    public async Task Container_Starts_AndRunsSql()
    {
        var exitCode = await _postgres.ExecuteScriptAsync("SELECT 1;", TestContext.Current.CancellationToken);

        exitCode.ShouldBe(0);
        _postgres.ConnectionString.ShouldContain("planner_tests");
    }
}
