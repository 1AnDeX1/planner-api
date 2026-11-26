using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planner.Domain.Projects;
using Planner.Domain.Sync;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Seed;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>The application started with <c>Seed:Demo=true</c>: the users, the projects and their data are there when it answers.</summary>
public sealed class SeededApiFactory : DatabaseApiFactory
{
    /// <summary>A value for tests only; the real demo password comes from the environment.</summary>
    public const string Password = "demo-password-for-tests-only";

    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Hangfire:ServerEnabled"] = "false",
        ["Seed:Demo"] = "true",
        ["Seed:Password"] = Password,
    };

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

/// <summary>The seed is asked for in the Production environment: the application must refuse to start.</summary>
public sealed class ProductionSeedApiFactory : DatabaseApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Hangfire:ServerEnabled"] = "false",
        ["Seed:Demo"] = "true",
        ["Seed:Password"] = SeededApiFactory.Password,
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment("Production");
    }
}

public class DemoSeedTests : IClassFixture<SeededApiFactory>
{
    private const string LeadEmail = "lead@demo.local";
    private const string DeveloperEmail = "dev@demo.local";

    private readonly SeededApiFactory _factory;

    public DemoSeedTests(SeededApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> LoginAsync(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = SeededApiFactory.Password }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var json = await response.ReadJsonAsync();
        return json.RootElement.GetProperty("accessToken").GetString()!;
    }

    private async Task<(int Users, int Connections, int Projects, int Runs, int Issues, int Members)> CountsAsync()
        => await _factory.QueryAsync(async db => (
            await db.Users.CountAsync(Ct),
            await db.TrackerConnections.CountAsync(Ct),
            await db.Projects.CountAsync(Ct),
            await db.SyncRuns.CountAsync(Ct),
            await db.Issues.CountAsync(Ct),
            await db.Set<ProjectMember>().CountAsync(Ct)));

    [DockerFact]
    public async Task AfterStart_BothUsersExist_AndTheProjectsAreImported()
    {
        var client = _factory.CreateClient();
        var leadToken = await LoginAsync(client, LeadEmail);
        var developerToken = await LoginAsync(client, DeveloperEmail);

        var listed = await client.GetAsync("/api/v1/projects", leadToken);
        listed.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var projects = await listed.ReadJsonAsync();
        var byKey = projects.RootElement.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("externalKey").GetString()!);
        byKey.Keys.Order().ShouldBe(["DEMO", "SMALL"]);

        // The data is there, and the readiness says what it allows.
        byKey["DEMO"].GetProperty("readiness").GetProperty("level").GetString().ShouldBe("green");
        byKey["DEMO"].GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(Truth.Eligible("DEMO").Count);
        byKey["SMALL"].GetProperty("readiness").GetProperty("level").GetString().ShouldBe("red");
        byKey["SMALL"].GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(Truth.Eligible("SMALL").Count);

        // The lead leads both projects; the developer is a developer in both.
        using var me = await (await client.GetAsync("/api/v1/me", leadToken)).ReadJsonAsync();
        var leadMemberships = me.RootElement.GetProperty("memberships").EnumerateArray().ToArray();
        leadMemberships.Length.ShouldBe(2);
        leadMemberships.ShouldAllBe(membership => membership.GetProperty("role").GetString() == "teamLead");

        using var developer = await (await client.GetAsync("/api/v1/me", developerToken)).ReadJsonAsync();
        var memberships = developer.RootElement.GetProperty("memberships").EnumerateArray().ToArray();
        memberships.Select(membership => membership.GetProperty("projectName").GetString()).Order().ShouldBe(["Demo Shop", "Small Project"]);
        memberships.ShouldAllBe(membership => membership.GetProperty("role").GetString() == "developer");

        // Both imports were full runs and both are done.
        var runs = await _factory.QueryAsync(db => db.SyncRuns.AsNoTracking().ToListAsync(Ct));
        runs.Count.ShouldBe(2);
        runs.ShouldAllBe(run => run.Kind == SyncKind.Full && run.Status == SyncStatus.Succeeded);
        (await _factory.QueryAsync(db => db.Projects.AsNoTracking().AllAsync(project => project.LastFullSyncAt != null, Ct))).ShouldBeTrue();

        // The report says where the target time of the completed issues comes from.
        var demoId = byKey["DEMO"].GetProperty("id").GetGuid();
        using var quality = await (await client.GetAsync($"/api/v1/projects/{demoId}/data-quality", leadToken)).ReadJsonAsync();
        quality.RootElement.GetProperty("targetSources").EnumerateArray().Sum(item => item.GetProperty("completedCount").GetInt32()).ShouldBe(Truth.Completed("DEMO").Count);
    }

    [DockerFact]
    public async Task AStartThatFindsEverythingThere_ChangesNothing()
    {
        _ = _factory.CreateClient();
        var before = await CountsAsync();

        // Two users, one connection, two projects, two runs, every completed issue of both, a lead and a developer in each project.
        before.ShouldBe((2, 1, 2, 2, Truth.Completed("DEMO").Count + Truth.Completed("SMALL").Count, 4));

        // The second start: the same steps, each of which finds its work done.
        await _factory.Services.SeedDemoDataIfEnabledAsync(Ct);

        (await CountsAsync()).ShouldBe(before);
    }
}

public class ProductionSeedTests
{
    [DockerFact]
    public void SeedDemoInProduction_RefusesToStart()
    {
        using var factory = new ProductionSeedApiFactory();

        var thrown = Should.Throw<Exception>(() => factory.CreateClient());

        Messages(thrown).ShouldContain(message => message.Contains("Seed:Demo", StringComparison.Ordinal) && message.Contains("Production", StringComparison.Ordinal));
    }

    private static IEnumerable<string> Messages(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            yield return current.Message;
        }
    }
}
