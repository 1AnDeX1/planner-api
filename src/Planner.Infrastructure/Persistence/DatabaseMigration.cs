using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Planner.Infrastructure.Persistence;

public static class DatabaseMigration
{
    public const string ConfigurationKey = "Database:MigrateOnStartup";

    /// <summary>
    /// Applies pending migrations when <c>Database:MigrateOnStartup</c> is true (Development and docker compose set it;
    /// production leaves it off and migrates as a separate step).
    /// </summary>
    public static async Task MigrateDatabaseIfEnabledAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        if (!services.GetRequiredService<IConfiguration>().GetValue<bool>(ConfigurationKey))
        {
            return;
        }

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync(ct);
    }
}
