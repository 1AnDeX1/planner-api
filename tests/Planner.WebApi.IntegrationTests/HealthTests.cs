using System.Net;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests;

public class HealthReadyTests(DatabaseApiFactory factory) : IClassFixture<DatabaseApiFactory>
{
    [DockerFact]
    public async Task Ready_WithAMigratedDatabase_Returns200_AndOnlyTheStatus()
    {
        var response = await factory.CreateClient().GetAsync("/health/ready", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe("{\"status\":\"ok\"}");
    }
}

/// <summary>A database with no schema and no migration run: the application is up but must not be sent traffic.</summary>
public sealed class UnmigratedApiFactory : PlannerApiFactory
{
    private readonly Lazy<string> _connectionString = new(PostgresServer.CreateBlankDatabase);

    protected override string ConnectionString => _connectionString.Value;
}

public class HealthNotReadyTests(UnmigratedApiFactory unmigrated) : IClassFixture<UnmigratedApiFactory>
{
    [DockerFact]
    public async Task Ready_WhenMigrationsAreNotApplied_Returns503_AndSaysNothingElse()
    {
        var response = await unmigrated.CreateClient().GetAsync("/health/ready", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe("{\"status\":\"degraded\"}");
    }

    [DockerFact]
    public async Task Live_IsStill200_WhenTheApplicationIsNotReady()
    {
        var response = await unmigrated.CreateClient().GetAsync("/health/live", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe("{\"status\":\"ok\"}");
    }
}

public class HealthDatabaseGoneTests : IAsyncLifetime
{
    private readonly DatabaseApiFactory _factory = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    [DockerFact]
    public async Task Ready_GoesFrom200To503_WhenTheDatabaseDisappears_WithoutAConnectionString()
    {
        var client = _factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        (await client.GetAsync("/health/ready", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The database is dropped under the running application (the shared test container is not stopped: other tests use it).
        var connectionString = _factory.DatabaseConnectionString;
        await PostgresServer.DropDatabaseAsync(connectionString);

        var response = await client.GetAsync("/health/ready", ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        body.ShouldBe("{\"status\":\"degraded\"}");
        body.ShouldNotContain("Host=", Case.Insensitive);
        body.ShouldNotContain("Password", Case.Insensitive);
        (await client.GetAsync("/health/live", ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}

public class HealthWithoutDatabaseTests(PlannerApiFactory factory) : IClassFixture<PlannerApiFactory>
{
    [Fact]
    public async Task Ready_WhenTheDatabaseIsUnreachable_Returns503()
    {
        var response = await factory.CreateClient().GetAsync("/health/ready", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldBe("{\"status\":\"degraded\"}");
        body.ShouldNotContain("127.0.0.1");
    }

    [Fact]
    public async Task Live_DoesNotDependOnTheDatabase()
    {
        var response = await factory.CreateClient().GetAsync("/health/live", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe("{\"status\":\"ok\"}");
    }
}
