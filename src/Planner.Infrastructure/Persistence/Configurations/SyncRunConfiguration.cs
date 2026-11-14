using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Projects;
using Planner.Domain.Sync;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.Persistence.Conversions;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>docs/DATABASE.md, 4.15.</summary>
public sealed class SyncRunConfiguration : IEntityTypeConfiguration<SyncRun>
{
    public const string Table = "sync_run";

    /// <summary>The partial unique index that lets a project have one active run only.</summary>
    public const string ActiveRunIndex = "ux_sync_run_active_project";

    public void Configure(EntityTypeBuilder<SyncRun> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "kind"), EnumColumns.CheckSql<SyncKind>("kind"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "status"), EnumColumns.CheckSql<SyncStatus>("status"));
        });

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();

        builder.Property(r => r.ProjectId).IsRequired();
        builder.Property(r => r.Kind).HasSnakeCaseEnum().IsRequired();
        builder.Property(r => r.Status).HasSnakeCaseEnum().IsRequired();
        builder.Property(r => r.RequestedByUserId);
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.Property(r => r.StartedAt);
        builder.Property(r => r.FinishedAt);
        builder.Property(r => r.FetchedCount).IsRequired().HasDefaultValue(0);
        builder.Property(r => r.UpsertedCount).IsRequired().HasDefaultValue(0);
        builder.Property(r => r.EligibleCount).IsRequired().HasDefaultValue(0);
        builder.Property(r => r.IneligibleCount).IsRequired().HasDefaultValue(0);
        builder.Property(r => r.WatermarkBefore);
        builder.Property(r => r.WatermarkAfter);
        builder.Property(r => r.Error);
        builder.Property(r => r.HangfireJobId);

        builder.HasOne<Project>().WithMany().HasForeignKey(r => r.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.RequestedByUserId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(r => new { r.ProjectId, r.StartedAt }).HasDatabaseName("ix_sync_run_project_started").IsDescending(false, true);

        // One queued or running import per project: it protects the tracker's quota and the data from two writers.
        builder.HasIndex(r => r.ProjectId)
            .HasDatabaseName(ActiveRunIndex)
            .IsUnique()
            .HasFilter("status IN ('queued', 'running')");
    }
}
