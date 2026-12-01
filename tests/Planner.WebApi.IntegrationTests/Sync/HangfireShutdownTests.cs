using System.Diagnostics;
using Hangfire;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Planner.Application.Abstractions.Forecasting;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.Sync;

/// <summary>
/// The tests that run a real Hangfire server share this collection, so that they run one after another: the job storage of Hangfire is a
/// process-wide static.
/// </summary>
[CollectionDefinition(Name)]
public sealed class HangfireTestGroup
{
    public const string Name = "hangfire";
}

/// <summary>What the test knows about <see cref="SlowJob"/>.</summary>
public sealed class SlowJobGate
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>A job that is busy for a while and cannot be told to stop, as a computation that is between two checks of its token.</summary>
public sealed class SlowJob
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(3);

    private readonly SlowJobGate _gate;

    public SlowJob(SlowJobGate gate)
    {
        _gate = gate;
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync()
    {
        _gate.Started.TrySetResult();
        await Task.Delay(Duration, CancellationToken.None);
        _gate.Finished.TrySetResult();
    }
}

/// <summary>A history that takes a long time to build a model of: many issues of one type.</summary>
internal sealed class LargeHistoryProvider : IHistoryProvider
{
    private const int Issues = 60_000;

    public TaskCompletionSource<HistorySnapshot> Served { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<HistorySnapshot> GetAsync(Guid projectId, CancellationToken ct) => GetAsync(projectId, FeatureVariant.Creation, ct);

    public Task<HistorySnapshot> GetAsync(Guid projectId, FeatureVariant variant, CancellationToken ct)
    {
        var end = DateTimeOffset.UtcNow.AddDays(-1);
        var issues = new List<HistoricalIssue>(Issues);
        for (var g = 1; g <= Issues; g++)
        {
            var tokens = new string[25];
            for (var k = 0; k < tokens.Length; k++)
            {
                tokens[k] = "w" + (((g % 8) * 50) + (((g * 13) + (k * 7)) % 50));
            }

            issues.Add(new HistoricalIssue(
                new Guid(g, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]),
                "BIG-" + g,
                "story",
                new HashSet<string>(StringComparer.Ordinal) { "label" + (g % 20) },
                new HashSet<string>(StringComparer.Ordinal) { "component" + (g % 8) },
                tokens,
                null,
                end.AddMinutes(-g),
                30 + (g % 900),
                null,
                TargetSource.Worklog));
        }

        var snapshot = new HistorySnapshot(projectId, 1, issues, variant);
        Served.TrySetResult(snapshot);
        return Task.FromResult(snapshot);
    }
}

/// <summary>The application with a real job server, a slow job to enqueue and, when asked, a history that is slow to build a model of.</summary>
internal sealed class ShutdownApiFactory : DatabaseApiFactory
{
    private readonly LargeHistoryProvider? _history;

    public ShutdownApiFactory(LargeHistoryProvider? history = null)
    {
        _history = history;
    }

    public SlowJobGate Gate { get; } = new();

    protected override IReadOnlyDictionary<string, string?> Overrides => new Dictionary<string, string?>
    {
        ["Hangfire:ServerEnabled"] = "true",
        ["Hangfire:WorkerCount"] = "2",
        ["Seed:Demo"] = "false",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(Gate);
            if (_history is not null)
            {
                services.RemoveAll<IHistoryProvider>();
                services.AddSingleton<IHistoryProvider>(_history);
            }
        });
    }
}

/// <summary>
/// The application stops while a background job runs. The host is stopped twice at once here (by the test factory and by the application's
/// own <c>Run</c>, which sees the stopping signal), and the job server has to survive that: stop once, make every caller wait, end.
/// </summary>
[Collection(HangfireTestGroup.Name)]
public class HangfireShutdownTests
{
    // Far above what a stop needs, far below the two minutes after which the factory gives up: a hang fails here, with its own name.
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task StartSlowJobAsync(ShutdownApiFactory factory)
    {
        factory.Services.GetRequiredService<IBackgroundJobClient>().Enqueue<SlowJob>(job => job.RunAsync());
        await factory.Gate.Started.Task.WaitAsync(StartLimit, Ct);
    }

    [DockerFact]
    public async Task StoppingTheApplication_WhileAJobRuns_WaitsForTheJob_AndEnds()
    {
        var factory = new ShutdownApiFactory();
        await StartSlowJobAsync(factory);

        await factory.DisposeAsync().AsTask().WaitAsync(StopLimit, Ct);

        factory.Gate.Finished.Task.IsCompleted.ShouldBeTrue("the services must not be disposed under a running job");
    }

    [DockerFact]
    public async Task StoppingTheJobServerTwiceAtOnce_MakesBothCallersWait_AndBothEnd()
    {
        var factory = new ShutdownApiFactory();
        await StartSlowJobAsync(factory);
        var server = factory.Services.GetServices<IHostedService>().Single(service => service.GetType().Name == "HangfireServerHost");

        var first = Task.Run(() => server.StopAsync(CancellationToken.None), Ct);
        var second = Task.Run(() => server.StopAsync(CancellationToken.None), Ct);

        var earliest = await Task.WhenAny(first, second).WaitAsync(StopLimit, Ct);
        factory.Gate.Finished.Task.IsCompleted.ShouldBeTrue("no caller is told the server has stopped while a job still runs");
        await earliest;
        await Task.WhenAll(first, second).WaitAsync(StopLimit, Ct);
        await factory.DisposeAsync().AsTask().WaitAsync(StopLimit, Ct);
    }

    [DockerFact]
    public async Task StoppingTheApplication_WhileTheModelIsBuilt_CancelsTheBuild_AndEndsQuickly()
    {
        var history = new LargeHistoryProvider();
        var factory = new ShutdownApiFactory(history);
        var world = await SyncWorld.SetUpAsync(factory, "SMALL");
        var models = factory.Services.GetRequiredService<IForecastModelProvider>();
        var parameters = ForecastParameters.Default;

        // The real job, through the real job server; it is building the model when the application stops.
        factory.Services.GetRequiredService<IForecastModelWarmer>().Request(world.ProjectId);
        var served = await history.Served.Task.WaitAsync(StartLimit, Ct);

        // A second caller of the same build (as a forecast that arrives meanwhile): it sees what becomes of the build itself.
        var build = models.GetAsync(served, parameters, TextMode.Words, DateTimeOffset.UtcNow, CancellationToken.None);
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        build.IsCompleted.ShouldBeFalse("the history must be large enough for the build to be still running");

        var watch = Stopwatch.StartNew();
        await factory.DisposeAsync().AsTask().WaitAsync(StopLimit, Ct);

        await Should.ThrowAsync<OperationCanceledException>(() => build.WaitAsync(StopLimit, Ct));
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
    }
}

/// <summary>
/// Hangfire keeps the storage and the job activator in process-wide statics, which every application of the process that configures it
/// overwrites. An application must use its own: here a second one configures Hangfire in between and is then gone.
/// </summary>
[Collection(HangfireTestGroup.Name)]
public class HangfireIsolationTests
{
    [DockerFact]
    public async Task AnApplication_UsesItsOwnStorageAndActivator_WhateverAnotherOneConfigured()
    {
        await using var first = new DatabaseApiFactory();
        first.Services.GetRequiredService<IGlobalConfiguration>().ShouldNotBeNull();

        var second = new DatabaseApiFactory();
        second.Services.GetRequiredService<IGlobalConfiguration>().ShouldNotBeNull();
        await second.DisposeAsync();

        var database = new Npgsql.NpgsqlConnectionStringBuilder(first.DatabaseConnectionString).Database!;
        first.Services.GetRequiredService<JobStorage>().ToString()!.ShouldContain(database);

        // What the job server does for every job: a scope of the activator, and the job from it. With the activator of the application that
        // is gone this throws ObjectDisposedException.
        var activator = first.Services.GetRequiredService<JobActivator>();
#pragma warning disable CS0618 // The overload without a context is enough to see whose services the activator creates jobs from.
        using var scope = activator.BeginScope();
#pragma warning restore CS0618
        scope.Resolve(typeof(Planner.Infrastructure.BackgroundJobs.SyncJob)).ShouldNotBeNull();
    }
}
