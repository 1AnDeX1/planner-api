using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Planner.Domain.Projects;
using Planner.Infrastructure.Persistence;
using Planner.WebApi.IntegrationTests.Sync;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>
/// The clock of the application in these tests: the real time until a test sets another one (and back). It can be set to the past, which
/// <c>FakeTimeProvider</c> does not allow. Tokens are issued by it and validated by the real clock, so a test sets it only after signing in.
/// </summary>
public sealed class SettableTimeProvider : TimeProvider
{
    private DateTimeOffset? _now;

    /// <summary>Sets the time the application sees; null puts the real time back.</summary>
    public void Set(DateTimeOffset? now) => _now = now;

    public override DateTimeOffset GetUtcNow() => _now ?? base.GetUtcNow();
}

/// <summary>The application with the demo tracker, the job scheduler of the tests, and a clock the tests can set.</summary>
public sealed class ForecastApiFactory : SyncApiFactory
{
    public ForecastApiFactory()
    {
    }

    /// <param name="database">Where the database comes from (see <see cref="DatabaseApiFactory"/>).</param>
    internal ForecastApiFactory(Func<string>? database) : base(database)
    {
    }

    public SettableTimeProvider Time { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        // Every answer says how many commands its request sent to the database (the SQL budget tests read it).
        builder.CountSqlCommands();

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
        });
    }
}

/// <summary>
/// One application with DEMO and SMALL imported (roles confirmed as the demo seed does), a developer in DEMO, and a project whose history was
/// never imported. Shared by the forecast tests, which run one after another and put back what they change.
/// </summary>
public sealed class ForecastFixture : IAsyncLifetime
{
    internal ForecastApiFactory Factory { get; } = new();

    internal SyncWorld Demo { get; private set; } = null!;

    internal SyncWorld Small { get; private set; } = null!;

    /// <summary>A project (SMALL) of another user whose history was never imported.</summary>
    internal SyncWorld NoHistory { get; private set; } = null!;

    internal Registered Developer { get; private set; } = null!;

    internal Registered Stranger { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Demo = await SyncWorld.SetUpAsync(Factory, "DEMO");
        Small = await SyncWorld.SetUpAsync(Factory, "SMALL");
        NoHistory = await SyncWorld.SetUpAsync(Factory, "SMALL");

        foreach (var world in new[] { Demo, Small })
        {
            await ConfirmWorkflowRolesAsync(world);
            await world.StartSyncAcceptedAsync("full");
        }

        Developer = await SyncWorld.AddMemberAsync(Factory, Demo, ProjectRole.Developer);
        Stranger = await Demo.Client.RegisterAsync();
    }

    public async ValueTask DisposeAsync() => await Factory.DisposeAsync();

    internal Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query) => Factory.QueryAsync(query);

    /// <summary>Changes the project through its aggregate, as a use case of a later plan will.</summary>
    internal async Task ChangeProjectAsync(Guid projectId, Action<Project> change)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var project = await db.Projects.Include(p => p.Members).Include(p => p.Statuses).SingleAsync(p => p.Id == projectId, TestContext.Current.CancellationToken);
        change(project);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task ConfirmWorkflowRolesAsync(SyncWorld world)
    {
        using var statuses = await world.GetJsonAsync("/statuses");
        var confirmations = statuses.RootElement.EnumerateArray()
            .Where(status => status.GetProperty("inWorkflow").GetBoolean())
            .Select(status => new { statusId = status.GetProperty("id").GetGuid(), role = status.GetProperty("suggestedRole").GetString() })
            .ToArray();

        var response = await world.SendAsync(HttpMethod.Put, "/status-mapping", new { statuses = confirmations });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}

[CollectionDefinition(Name)]
public sealed class ForecastTestGroup : ICollectionFixture<ForecastFixture>
{
    public const string Name = "forecast";
}
