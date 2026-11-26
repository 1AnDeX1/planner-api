using Hangfire.PostgreSql;
using Hangfire.PostgreSql.Factories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// Readiness: the Hangfire storage (the <c>hangfire</c> schema of the database) answers a cheap read. The probe has a storage object of
/// its own, made from the same connection string and options as the real one, and does <b>not</b> go through <c>JobStorage.Current</c>:
/// that is a process-wide static that whoever configures Hangfire last overwrites, and a probe must neither depend on it nor change it
/// (two hosts in one process, as in the integration tests, would otherwise swap their job storage under each other).
/// The object is made on the first probe that can reach the database (creating it prepares the schema, as the real storage does) and kept.
/// Hangfire's own calls are synchronous and retry a dead database for a long time, so the probe runs on a worker, is given
/// <see cref="Limit"/> to answer, and is not started again while the previous attempt is still stuck (a stuck probe is "not ready").
/// </summary>
public sealed class HangfireStorageHealthCheck : IHealthCheck
{
    public const string Name = "job-storage";

    /// <summary>How long the storage has to answer.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    private readonly IConfiguration _configuration;

    public HangfireStorageHealthCheck(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    private readonly object _gate = new();
    private PostgreSqlStorage? _storage;
    private Task<bool>? _running;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        Task<bool> attempt;
        lock (_gate)
        {
            // An attempt that has not finished is not repeated: the caller is told the storage does not answer.
            if (_running is { IsCompleted: false })
            {
                return Unavailable();
            }

            attempt = _running = Task.Run(Probe, CancellationToken.None);
        }

        var finished = await Task.WhenAny(attempt, Task.Delay(Limit, cancellationToken));
        return finished == attempt && await attempt ? HealthCheckResult.Healthy() : Unavailable();
    }

    // The exception text may carry the connection string: nothing of it is passed on.
    private static HealthCheckResult Unavailable() => HealthCheckResult.Unhealthy("The job storage does not answer.");

    private bool Probe()
    {
        try
        {
            using var connection = Storage().GetConnection();
            connection.GetAllEntriesFromHash("planner:readiness-probe");
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private PostgreSqlStorage Storage()
    {
        lock (_gate)
        {
            if (_storage is not null)
            {
                return _storage;
            }
        }

        var connectionString = _configuration.GetConnectionString(PersistenceConfiguration.ConnectionStringName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{PersistenceConfiguration.ConnectionStringName} is not configured.");
        var options = HangfireHosting.StorageOptions();
        var storage = new PostgreSqlStorage(new NpgsqlConnectionFactory(connectionString, options, _ => { }), options);

        lock (_gate)
        {
            return _storage ??= storage;
        }
    }
}
