using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Planner.Application.Features.Analytics;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Seed;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.DemoFeedback;

/// <summary>The feedback seed is asked for in the Production environment: the application must refuse to start.</summary>
public sealed class ProductionFeedbackApiFactory : DatabaseApiFactory
{
    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Hangfire:ServerEnabled"] = "false",
        ["Seed:Demo"] = "false",
        ["Seed:DemoFeedback"] = "true",
    };

    protected override string EnvironmentName => "Production";
}

internal sealed class NamedEnvironment : IHostEnvironment
{
    public NamedEnvironment(string name)
    {
        EnvironmentName = name;
    }

    public string EnvironmentName { get; set; }

    public string ApplicationName { get; set; } = "tests";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>Plan 12, test 10: what the seed refuses to do, and says why.</summary>
[Collection(DemoFeedbackTestGroup.Name)]
public class DemoFeedbackGuardTests
{
    private readonly DemoFeedbackFixture _fixture;

    public DemoFeedbackGuardTests(DemoFeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IEnumerable<string> Messages(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            yield return current.Message;
        }
    }

    private static readonly IReadOnlyDictionary<string, string?> FeedbackOn = new Dictionary<string, string?> { ["Seed:DemoFeedback"] = "true" };

    [DockerFact]
    public void InProduction_TheApplicationRefusesToStart_AndNamesTheKey()
    {
        using var factory = new ProductionFeedbackApiFactory();

        var thrown = Should.Throw<Exception>(() => factory.CreateClient());

        // The production check of the configuration comes first and lists the key.
        Messages(thrown).ShouldContain(message => message.Contains("Seed:DemoFeedback", StringComparison.Ordinal));
    }

    [Fact]
    public void TheProductionValidator_ListsTheFlag()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Seed:DemoFeedback"] = "true" })
            .Build();

        ProductionConfigValidator.Problems(configuration).ShouldContain(problem => problem.Contains("Seed:DemoFeedback", StringComparison.Ordinal));

        var off = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Seed:DemoFeedback"] = "false" }).Build();
        ProductionConfigValidator.Problems(off).ShouldNotContain(problem => problem.Contains("Seed:DemoFeedback", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSeedItself_RefusesInProduction_EvenWithoutTheValidator()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Seed:DemoFeedback"] = "true" })
            .Build();
        await using var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton<IHostEnvironment>(new NamedEnvironment("Production"))
            .AddLogging()
            .BuildServiceProvider();

        var thrown = await Should.ThrowAsync<InvalidOperationException>(() => services.SeedDemoFeedbackIfEnabledAsync(Ct));

        thrown.Message.ShouldContain("Seed:DemoFeedback");
        thrown.Message.ShouldContain("Production");
    }

    [DockerFact]
    public void WithoutTheDemoSeed_OnAnEmptyDatabase_TheStartFails_SayingSeedDemoComesFirst()
    {
        // The database has the schema and nothing else: no demo users, no connection, no project.
        using var factory = new DemoFeedbackApiFactory(null, new Dictionary<string, string?> { ["Seed:Demo"] = "false", ["Seed:DemoFeedback"] = "true" });

        var thrown = Should.Throw<Exception>(() => factory.CreateClient());

        Messages(thrown).ShouldContain(message => message.Contains("Seed:Demo=true", StringComparison.Ordinal));
    }

    [DockerFact]
    public void WithoutTheDemoProjectOnTheDemoConnection_TheStartFails_SayingSeedDemoComesFirst()
    {
        // The users and the connection are there, the project with the key DEMO is not (another project of that key elsewhere would not do either).
        using var factory = _fixture.StartPrepared(
            new Dictionary<string, string?> { ["Seed:Demo"] = "false", ["Seed:DemoFeedback"] = "true" },
            database => DemoFeedbackSql.ExecuteAsync(database, "UPDATE planner.project SET external_key = 'GONE' WHERE external_key = 'DEMO'"));

        var thrown = Should.Throw<Exception>(() => factory.CreateClient());

        Messages(thrown).ShouldContain(message => message.Contains("DEMO", StringComparison.Ordinal) && message.Contains("Seed:Demo=true", StringComparison.Ordinal));
    }

    [DockerFact]
    public async Task AGroupTooLarge_IsRefusedByTheSpecification_AndNothingIsMade()
    {
        var database = string.Empty;
        using var factory = _fixture.StartPrepared(
            FeedbackOn,
            async connection =>
            {
                database = connection;
                await DemoFeedbackSql.ExecuteAsync(connection, "UPDATE planner.project SET forecast_parameters = jsonb_set(forecast_parameters, '{kMinGroup}', '8') WHERE external_key = 'DEMO'");
            });

        var thrown = Should.Throw<Exception>(() => factory.CreateClient());

        Messages(thrown).ShouldContain(message => message.Contains("kMinGroup", StringComparison.Ordinal));
        database.ShouldNotBeEmpty();
        await using var db = PlannerDb(database);
        (await db.Users.CountAsync(Ct)).ShouldBe(2, "the refusal comes before the first author is made");
    }

    [DockerFact]
    public async Task TheGroupSizeIsTheProjects_AGroupOfFiveHidesTheMonthBeforeTheLastAllTheSame()
    {
        await using var factory = _fixture.StartPrepared(
            FeedbackOn,
            connection => DemoFeedbackSql.ExecuteAsync(connection, "UPDATE planner.project SET forecast_parameters = jsonb_set(forecast_parameters, '{kMinGroup}', '5') WHERE external_key = 'DEMO'"));
        var lead = await DemoSession.SignInAsync(factory);

        var trust = await TrustAtDay.AskAsync(factory, lead.DemoId, lead.UserId, new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero), 24);

        trust.MinAuthors.ShouldBe(5);
        trust.Months.Select(month => (month.Month, month.Hidden)).ShouldBe(
        [
            ("2026-04", false), ("2026-05", false), ("2026-06", false), ("2026-07", false), ("2026-08", true), ("2026-09", false),
        ]);
        var plan = DemoFeedbackSpec.Build(5, new DemoMonth(2026, 9));
        (await factory.PredictionsAsync(lead.DemoId)).Count(row => row.Status == "ok").ShouldBe(plan.Total);
        (await factory.CountAsync("identity.asp_net_users")).ShouldBe(2 + 5);
    }

    [DockerFact]
    public async Task ResetOrLinkAccountsWithoutTheFlag_DoNothing_AndSayTheyWereIgnored()
    {
        await using var factory = _fixture.Start(new Dictionary<string, string?> { ["Seed:DemoFeedbackReset"] = "true", ["Seed:DemoFeedbackLinkAccounts"] = "true" });
        _ = factory.CreateClient();

        (await factory.CountAsync("planner.prediction")).ShouldBe(0);
        (await factory.CountAsync("identity.asp_net_users")).ShouldBe(2);
        factory.Logs.EventsSince(0).ShouldContain(logged => logged.Template.Contains("nothing is done", StringComparison.Ordinal));
        factory.Services.GetRequiredService<TimeProvider>().ShouldBeSameAs(TimeProvider.System);
    }

    private static AppDbContext PlannerDb(string connectionString)
        => new(new DbContextOptionsBuilder<AppDbContext>().Configure(connectionString).Options);

    [Fact]
    public void TheThresholdsOfTheAnalytics_AreWhatTheSpecificationReads()
    {
        // The plan takes the size of a group and the smallest sample from the analytics, not from numbers of its own.
        var plan = DemoFeedbackSpec.Build(AnalyticsRules.GroupSize(1), new DemoMonth(2026, 9));

        plan.GroupSize.ShouldBe(AnalyticsRules.MinGroupFloor);
        plan.ForecastsBy(1).ShouldBe(AnalyticsRules.MinSamples - 1);
    }
}
