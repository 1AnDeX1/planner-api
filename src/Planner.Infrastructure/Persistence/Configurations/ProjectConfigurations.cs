using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.Persistence.Conversions;
using Planner.Infrastructure.Persistence.Json;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>docs/DATABASE.md, 4.3. Members are part of the aggregate.</summary>
public sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> builder)
    {
        builder.ToTable("project", table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName("project", "work_day_minutes"), "work_day_minutes BETWEEN 1 AND 1440");
            table.HasCheckConstraint(EnumColumns.CheckName("project", "auto_sync_mode"), EnumColumns.CheckSql<AutoSyncMode>("auto_sync_mode"));
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();

        builder.Property(p => p.ConnectionId).IsRequired();
        builder.Property(p => p.ExternalId).IsRequired();
        builder.Property(p => p.ExternalKey).IsRequired();
        builder.Property(p => p.Name).IsRequired();

        builder.Property(p => p.WorkDayMinutes).IsRequired().HasDefaultValue(Project.DefaultWorkDayMinutes).HasSentinel(Project.DefaultWorkDayMinutes);
        builder.Property(p => p.ForecastParameters).HasJsonColumn().IsRequired();
        builder.Property(p => p.EligibilitySettings).HasJsonColumn().IsRequired();
        builder.Property(p => p.ComplexityMapping).HasJsonColumn().IsRequired();
        builder.Property(p => p.TrackerSettings).HasJsonColumn().IsRequired().HasDefaultValueSql("'{}'::jsonb");

        builder.Property(p => p.ComplexityMappingVersion).IsRequired().HasDefaultValue(0);
        builder.Property(p => p.IndexVersion).IsRequired().HasDefaultValue(1).HasSentinel(1);

        builder.Property(p => p.AutoSyncMode).HasSnakeCaseEnum().IsRequired().HasDefaultValue(AutoSyncMode.Off);

        builder.Property(p => p.SyncWatermark);
        builder.Property(p => p.LastFullSyncAt);
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.UpdatedAt).IsRequired();
        builder.Property(p => p.ArchivedAt);

        builder.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.HasOne<TrackerConnection>().WithMany().HasForeignKey(p => p.ConnectionId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(p => p.Members).WithOne().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Members).UsePropertyAccessMode(PropertyAccessMode.Field);


        builder.HasIndex(p => new { p.ConnectionId, p.ExternalKey }).HasDatabaseName("ux_project_connection_external_key").IsUnique();
    }
}

/// <summary>docs/DATABASE.md, 4.5. The key is <c>(project_id, user_id)</c>.</summary>
public sealed class ProjectMemberConfiguration : IEntityTypeConfiguration<ProjectMember>
{
    public const string Table = "project_member";

    public void Configure(EntityTypeBuilder<ProjectMember> builder)
    {
        builder.ToTable(Table, table =>
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "role"), EnumColumns.CheckSql<ProjectRole>("role")));

        builder.HasKey(m => new { m.ProjectId, m.UserId });

        builder.Property(m => m.Role).HasSnakeCaseEnum().IsRequired();
        builder.Property(m => m.AddedAt).IsRequired();

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.AddedByUserId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(m => m.UserId).HasDatabaseName("ix_project_member_user_id");
    }
}
