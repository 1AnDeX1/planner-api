using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Auditing;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using Planner.Domain.Sprints;
using Planner.Domain.Sync;
using Planner.Infrastructure.Identity;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// One model for ASP.NET Identity (schema <c>identity</c>, users only) and the domain (schema <c>planner</c>), see ADR 0005.
/// Configurations live in <c>Persistence/Configurations</c> and follow docs/DATABASE.md exactly.
/// </summary>
public sealed class AppDbContext : IdentityUserContext<ApplicationUser, Guid>
{
    public const string PlannerSchema = "planner";
    public const string IdentitySchema = "identity";

    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<TrackerConnection> TrackerConnections => Set<TrackerConnection>();

    public DbSet<TrackerPerson> TrackerPeople => Set<TrackerPerson>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<Issue> Issues => Set<Issue>();

    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();

    public DbSet<Prediction> Predictions => Set<Prediction>();

    public DbSet<SprintPlan> SprintPlans => Set<SprintPlan>();

    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.HasDefaultSchema(PlannerSchema);
        builder.HasPostgresExtension("pg_trgm");
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
