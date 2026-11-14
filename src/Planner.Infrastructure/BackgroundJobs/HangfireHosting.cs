using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Jobs;
using Planner.Application.Features.Sync;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.BackgroundJobs;

public static class HangfireHosting
{
    public const string SchemaName = "hangfire";
    public const string IncrementalJobId = "sync-incremental";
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
    /// </summary>
    public static IServiceCollection AddBackgroundJobs(this IServiceCollection services)
    {
        services.AddHangfire((provider, configuration) =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString(PersistenceConfiguration.ConnectionStringName)
                ?? throw new InvalidOperationException($"ConnectionStrings:{PersistenceConfiguration.ConnectionStringName} is not configured.");

            configuration
                .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                .UseSimpleAssemblyNameTypeSerializer()
                .UseRecommendedSerializerSettings()
                .UsePostgreSqlStorage(
                    bootstrapper => bootstrapper.UseNpgsqlConnection(connectionString),
                    StorageOptions());
        });

        services.AddScoped<SyncJob>();
        services.AddScoped<IncrementalSyncJob>();
        services.AddScoped<RefreshTokenCleanupJob>();
        services.AddScoped<SyncRunRetentionJob>();
        services.AddSingleton<IJobScheduler, HangfireJobScheduler>();
        services.AddHostedService<HangfireServerHost>();
        services.AddHostedService<IncrementalSyncRegistrar>();
        services.AddHostedService<CleanupJobsRegistrar>();
        return services;
    }
}

/// <summary>Runs the Hangfire server in this process when <c>Hangfire:ServerEnabled</c> is true.</summary>
internal sealed class HangfireServerHost(IServiceProvider services, IOptions<HangfireOptions> options) : IHostedService, IDisposable
{
    private BackgroundJobServer? _server;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.ServerEnabled)
        {
            return Task.CompletedTask;
        }

        // The global configuration (which also sets the DI-aware job activator) must exist before the server is created.
        services.GetRequiredService<IGlobalConfiguration>();
        _server = new BackgroundJobServer(
            new BackgroundJobServerOptions
            {
                WorkerCount = Math.Max(1, options.Value.WorkerCount),
                Activator = services.GetRequiredService<JobActivator>(),
            },
            services.GetRequiredService<JobStorage>());
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _server?.SendStop();
        _server?.Dispose();
        _server = null;
        return Task.CompletedTask;
    }

    public void Dispose() => _server?.Dispose();
}

/// <summary>Registers the recurring incremental import when the server and <c>Sync:IncrementalEnabled</c> are on.</summary>
internal sealed class IncrementalSyncRegistrar(
    IServiceProvider services,
    IOptions<HangfireOptions> hangfire,
    IOptions<SyncOptions> sync) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (hangfire.Value.ServerEnabled && sync.Value.IncrementalEnabled)
        {
            services.GetRequiredService<IGlobalConfiguration>();
            services.GetRequiredService<IRecurringJobManager>()
                .AddOrUpdate<IncrementalSyncJob>(HangfireHosting.IncrementalJobId, job => job.RunAsync(CancellationToken.None), sync.Value.IncrementalCron);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Registers the two cleanup jobs (plan 11) when this process runs the job server; they are always on, there is nothing to configure but the retention.</summary>
internal sealed class CleanupJobsRegistrar(IServiceProvider services, IOptions<HangfireOptions> hangfire) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (hangfire.Value.ServerEnabled)
        {
            services.GetRequiredService<IGlobalConfiguration>();
            var manager = services.GetRequiredService<IRecurringJobManager>();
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
