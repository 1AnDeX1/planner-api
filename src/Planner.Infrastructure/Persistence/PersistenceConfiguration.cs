using Microsoft.EntityFrameworkCore;

namespace Planner.Infrastructure.Persistence;

/// <summary>The single place that decides how <see cref="AppDbContext"/> talks to PostgreSQL (runtime and design time alike).</summary>
public static class PersistenceConfiguration
{
    public const string ConnectionStringName = "Postgres";
    public const string MigrationsHistoryTable = "ef_migrations_history";

    /// <summary>
    /// Npgsql with snake_case names. No retry strategy on purpose: <see cref="UnitOfWork"/> owns the transaction
    /// and a silent retry could repeat the side effects of a handler.
    /// </summary>
    public static DbContextOptionsBuilder<AppDbContext> Configure(this DbContextOptionsBuilder<AppDbContext> options, string connectionString)
    {
        ConfigureCore(options, connectionString);
        return options;
    }

    public static DbContextOptionsBuilder ConfigureCore(this DbContextOptionsBuilder options, string connectionString)
        => options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(MigrationsHistoryTable, AppDbContext.PlannerSchema))
            .UseSnakeCaseNamingConvention();
}
