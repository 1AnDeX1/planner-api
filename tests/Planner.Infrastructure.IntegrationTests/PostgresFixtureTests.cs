namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class PostgresFixtureTests(PostgresFixture postgres)
{
    [Fact(Skip = DockerAvailability.SkipMessage, SkipUnless = nameof(DockerAvailability.IsAvailable), SkipType = typeof(DockerAvailability))]
    public async Task Container_Starts_AndRunsSql()
    {
        var exitCode = await postgres.ExecuteScriptAsync("SELECT 1;", TestContext.Current.CancellationToken);

        exitCode.ShouldBe(0);
        postgres.ConnectionString.ShouldContain("planner_tests");
    }
}
