using Hangfire;
using Hangfire.AspNetCore;
using Hangfire.PostgreSql;
using Hangfire.PostgreSql.Factories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Jobs;
using Planner.Application.Features.Sync;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.BackgroundJobs;

public static class HangfireHosting
{
    public const string SchemaName = "hangfire";
    public const string IncrementalJobId = "sync-incremental";
    public const string WeeklyFullSyncJobId = "sync-full-weekly";

    /// <summary>
    /// Every quarter of an hour on Sunday from 00:00 to 05:45 UTC: the window of <see cref="Planner.Domain.Sync.SyncSchedule"/>. Not
    /// configurable: the job queues nothing outside that window.
    /// </summary>
    public const string WeeklyFullSyncCron = "*/15 0-5 * * 0";

    public const string RefreshTokenCleanupJobId = "cleanup-refresh-tokens";
    public const string SyncRunRetentionJobId = "cleanup-sync-runs";

    /// <summary>Every day at 03:30 UTC.</summary>
    public const string RefreshTokenCleanupCron = "30 3 * * *";

    /// <summary>Every Sunday at 04:00 UTC.</summary>
    public const string SyncRunRetentionCron = "0 4 * * 0";

    /// <summary>The options of the Hangfire storage: the schema <c>hangfire</c>, prepared by the library when it is first used.</summary>
    internal static PostgreSqlStorageOptions StorageOptions() => new() { SchemaName = SchemaName, PrepareSchemaIfNecessary = true };

    /// <summary>
    /// Hangfire on the same PostgreSQL database (schema <c>hangfire</c>, created by the library). Nothing is opened while services are
    /// registered: storage is created when first used. The server and the recurring job are decided by the options when the host starts,
    /// not now, because the configuration may still change between registration and start (tests do exactly that).
    /// <para>
    /// The storage and the job activator are <b>this application's own</b>, registered before the library's registrations. Those would hand out
    /// the process-wide statics <c>JobStorage.Current</c> and <c>JobActivator.Current</c>, which every application of the process overwrites
    /// when it configures Hangfire (the tests run many in one process): a server could then create the jobs from the services of another
    /// application, even of one that is gone.
    /// </para>
    /// </summary>
    public static IServiceCollection AddBackgroundJobs(this IServiceCollection services)
    {
        services.AddSingleton<JobStorage>(provider =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString(PersistenceConfiguration.ConnectionStringName)
                ?? throw new InvalidOperationException($"ConnectionStrings:{PersistenceConfiguration.ConnectionStringName} is not configured.");
            var options = StorageOptions();
            return new PostgreSqlStorage(new NpgsqlConnectionFactory(connectionString, options, _ => { }), options);
        });
        services.AddSingleton<JobActivator>(provider => new AspNetCoreJobActivator(provider.GetRequiredService<IServiceScopeFactory>()));

        services.AddHangfire((provider, configuration) => configuration
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UseStorage(provider.GetRequiredService<JobStorage>()));

        services.AddScoped<SyncJob>();
        services.AddScoped<IncrementalSyncJob>();
        services.AddScoped<WeeklyFullSyncJob>();
        services.AddScoped<RefreshTokenCleanupJob>();
        services.AddScoped<SyncRunRetentionJob>();
        services.AddScoped<ExtractConceptsJob>();
        services.AddScoped<BuildForecastModelJob>();
        services.AddSingleton<IJobScheduler, HangfireJobScheduler>();
        services.AddSingleton<IConceptIndexScheduler, HangfireConceptIndexScheduler>();
        services.AddSingleton<IForecastModelWarmer, HangfireForecastModelWarmer>();
        services.AddHostedService<HangfireServerHost>();
        services.AddHostedService<IncrementalSyncRegistrar>();
        services.AddHostedService<CleanupJobsRegistrar>();
        return services;
    }
}

/// <summary>
/// Runs the Hangfire server in this process when <c>Hangfire:ServerEnabled</c> is true.
/// <para>
/// <b>The server is stopped and disposed by exactly one caller.</b> A host can be stopped twice at once (the test host does it: its factory and the
/// application's own <c>Run</c>, which sees the stopping signal), and <see cref="BackgroundJobServer.Dispose"/> must not run twice in parallel: the
/// second call does not wait (Hangfire notes that somebody already does) and disposes the countdown the first one waits on, so that the workers
/// can no longer signal it and the first call never returns. The second caller would also go on to dispose the services under a job that still
/// runs. So the first caller owns the stop, and every other one waits for the same stop.
/// </para>
/// </summary>
internal sealed partial class HangfireServerHost : IHostedService, IDisposable
{
    private readonly IServiceProvider _services;
    private readonly IOptions<HangfireOptions> _options;
    private readonly ILogger<HangfireServerHost> _logger;

    private readonly object _gate = new();
    private BackgroundJobServer? _server;
    private Task _stopped = Task.CompletedTask;

    public HangfireServerHost(IServiceProvider services, IOptions<HangfireOptions> options, ILogger<HangfireServerHost> logger)
    {
        _services = services;
        _options = options;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Value.ServerEnabled)
        {
            return Task.CompletedTask;
        }

        // The global configuration (which also sets the DI-aware job activator) must exist before the server is created.
        _services.GetRequiredService<IGlobalConfiguration>();
        var server = new BackgroundJobServer(
            new BackgroundJobServerOptions
            {
                WorkerCount = Math.Max(1, _options.Value.WorkerCount),
                Activator = _services.GetRequiredService<JobActivator>(),
            },
            _services.GetRequiredService<JobStorage>());
        lock (_gate)
        {
            _server = server;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Tells the server to stop (the running jobs get their cancellation token), waits until they have ended and disposes it. The wait ends with the
    /// token of the host (its shutdown timeout): a job that does not end is then left behind, with a warning, rather than blocking the process.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        BackgroundJobServer? owned;
        TaskCompletionSource? completion = null;
        Task stopped;
        lock (_gate)
        {
            owned = _server;
            _server = null;
            if (owned is not null)
            {
                completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _stopped = completion.Task;
            }

            stopped = _stopped;
        }

        if (owned is null)
        {
            // Somebody else is stopping the server (or has stopped it): this caller must not return before that is done.
            await stopped.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            return;
        }

        try
        {
            owned.SendStop();
            await owned.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            LogJobsStillRunning(_logger);
        }
        finally
        {
            // Having been waited for (or given up on), Dispose does not wait again.
            owned.Dispose();
            completion!.SetResult();
        }
    }

    /// <summary>For a host that is disposed without being stopped; after a stop there is nothing left to do.</summary>
    public void Dispose()
    {
        BackgroundJobServer? owned;
        lock (_gate)
        {
            owned = _server;
            _server = null;
        }

        owned?.Dispose();
    }

    [LoggerMessage(EventId = 360, Level = LogLevel.Warning, Message = "The job server did not stop in the time of the shutdown: a background job is still running")]
    private static partial void LogJobsStillRunning(ILogger logger);
}

/// <summary>Registers the two recurring imports (incremental and weekly full) when the server and <c>Sync:IncrementalEnabled</c> are on.</summary>
internal sealed class IncrementalSyncRegistrar : IHostedService
{
    private readonly IServiceProvider _services;
    private readonly IOptions<HangfireOptions> _hangfire;
    private readonly IOptions<SyncOptions> _sync;

    public IncrementalSyncRegistrar(
        IServiceProvider services,
        IOptions<HangfireOptions> hangfire,
        IOptions<SyncOptions> sync)
    {
        _services = services;
        _hangfire = hangfire;
        _sync = sync;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_hangfire.Value.ServerEnabled && _sync.Value.IncrementalEnabled)
        {
            _services.GetRequiredService<IGlobalConfiguration>();
            var manager = _services.GetRequiredService<IRecurringJobManager>();
            manager.AddOrUpdate<IncrementalSyncJob>(
                HangfireHosting.IncrementalJobId, job => job.RunAsync(CancellationToken.None), _sync.Value.IncrementalCron);
            manager.AddOrUpdate<WeeklyFullSyncJob>(
                HangfireHosting.WeeklyFullSyncJobId,
                job => job.RunAsync(CancellationToken.None),
                HangfireHosting.WeeklyFullSyncCron,
                new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Registers the two cleanup jobs (plan 11) when this process runs the job server; they are always on, there is nothing to configure but the retention.</summary>
internal sealed class CleanupJobsRegistrar : IHostedService
{
    private readonly IServiceProvider _services;
    private readonly IOptions<HangfireOptions> _hangfire;

    public CleanupJobsRegistrar(IServiceProvider services, IOptions<HangfireOptions> hangfire)
    {
        _services = services;
        _hangfire = hangfire;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_hangfire.Value.ServerEnabled)
        {
            _services.GetRequiredService<IGlobalConfiguration>();
            var manager = _services.GetRequiredService<IRecurringJobManager>();
            var utc = new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc };

            manager.AddOrUpdate<RefreshTokenCleanupJob>(
                HangfireHosting.RefreshTokenCleanupJobId, job => job.RunAsync(CancellationToken.None), HangfireHosting.RefreshTokenCleanupCron, utc);
            manager.AddOrUpdate<SyncRunRetentionJob>(
                HangfireHosting.SyncRunRetentionJobId, job => job.RunAsync(CancellationToken.None), HangfireHosting.SyncRunRetentionCron, utc);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
