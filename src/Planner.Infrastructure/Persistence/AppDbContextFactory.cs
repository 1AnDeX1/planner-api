using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// Used by <c>dotnet ef</c> only, so that migration commands do not depend on the WebApi project.
/// The connection string comes from <c>ConnectionStrings__Postgres</c>; the default points at the local development database.
/// It is never used to create a model at runtime, and the database is not contacted when a migration is added.
/// </summary>
public sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    private const string LocalDevelopmentConnectionString =
        "Host=localhost;Port=5432;Database=planner;Username=planner;Password=planner_dev_password";

    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = LocalDevelopmentConnectionString;
        }

        var options = new DbContextOptionsBuilder<AppDbContext>().Configure(connectionString);
        return new AppDbContext(options.Options);
    }
}
