using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Planner.Domain.Auditing;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using Planner.Domain.Sync;
using Planner.Infrastructure.Identity;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// One model for ASP.NET Identity (schema <c>identity</c>, users only) and the domain (schema <c>planner</c>), see ADR 0005.
/// Configurations live in <c>Persistence/Configurations</c> and follow docs/DATABASE.md exactly.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityUserContext<ApplicationUser, Guid>(options)
{
    public const string PlannerSchema = "planner";
    public const string IdentitySchema = "identity";

    public DbSet<TrackerConnection> TrackerConnections => Set<TrackerConnection>();

    public DbSet<TrackerPerson> TrackerPeople => Set<TrackerPerson>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<Issue> Issues => Set<Issue>();

    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();

    public DbSet<Prediction> Predictions => Set<Prediction>();

    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    /// <summary>
    /// Saves the changes. When the timeline of an issue is replaced, the old intervals are deleted before the new ones are inserted,
    /// see <see cref="TimelineReplacement"/>; without a surrounding transaction the save opens its own, so that a failed save
    /// cannot leave an issue without its timeline.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var replaced = TimelineReplacement.Pending(this);
        if (replaced.Length == 0)
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        if (Database.CurrentTransaction is not null)
        {
            await TimelineReplacement.DeleteOldIntervalsAsync(this, replaced, cancellationToken);
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
        await TimelineReplacement.DeleteOldIntervalsAsync(this, replaced, cancellationToken);
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.HasDefaultSchema(PlannerSchema);
        builder.HasPostgresExtension("pg_trgm");
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
