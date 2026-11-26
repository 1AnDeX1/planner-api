using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// Readiness: the database accepts connections <b>and</b> every migration of the model is applied (an application that starts before
/// the migration step ran would answer 500s). Anything else is HTTP 503 on <c>/health/ready</c>.
/// </summary>
public sealed class DatabaseHealthCheck : IHealthCheck
{
    public const string Name = "database";
    public const string ReadyTag = "ready";

    private readonly AppDbContext _db;

    public DatabaseHealthCheck(AppDbContext db)
    {
        _db = db;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!await _db.Database.CanConnectAsync(cancellationToken))
        {
            return HealthCheckResult.Unhealthy("The database is not reachable.");
        }

        var pending = await _db.Database.GetPendingMigrationsAsync(cancellationToken);
        return pending.Any()
            ? HealthCheckResult.Unhealthy("The database has migrations that are not applied.")
            : HealthCheckResult.Healthy();
    }
}
