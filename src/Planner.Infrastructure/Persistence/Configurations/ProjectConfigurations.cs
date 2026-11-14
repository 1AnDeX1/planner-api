using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.Persistence.Conversions;
using Planner.Infrastructure.Persistence.Json;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>docs/DATABASE.md, 4.3. Members and statuses are part of the aggregate.</summary>
public sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> builder)
    {
        builder.ToTable("project");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();

        builder.Property(p => p.ConnectionId).IsRequired();
        builder.Property(p => p.ExternalId).IsRequired();
        builder.Property(p => p.ExternalKey).IsRequired();
        builder.Property(p => p.Name).IsRequired();

        builder.Property(p => p.WorkCalendar).HasJsonColumn().IsRequired();
        builder.Property(p => p.ForecastParameters).HasJsonColumn().IsRequired();
        builder.Property(p => p.EligibilitySettings).HasJsonColumn().IsRequired();
        builder.Property(p => p.ComplexityMapping).HasJsonColumn().IsRequired();
        builder.Property(p => p.TrackerSettings).HasJsonColumn().IsRequired().HasDefaultValueSql("'{}'::jsonb");

        builder.Property(p => p.ComplexityMappingVersion).IsRequired().HasDefaultValue(0);
        builder.Property(p => p.MappingVersion).IsRequired().HasDefaultValue(1).HasSentinel(1);
        builder.Property(p => p.IndexVersion).IsRequired().HasDefaultValue(1).HasSentinel(1);

        builder.Property(p => p.SyncWatermark);
        builder.Property(p => p.LastFullSyncAt);
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.UpdatedAt).IsRequired();
        builder.Property(p => p.ArchivedAt);

        builder.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.HasOne<TrackerConnection>().WithMany().HasForeignKey(p => p.ConnectionId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(p => p.Members).WithOne().HasForeignKey(m => m.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Members).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(p => p.Statuses).WithOne().HasForeignKey(s => s.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Statuses).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(p => new { p.ConnectionId, p.ExternalKey }).HasDatabaseName("ux_project_connection_external_key").IsUnique();
    }
}

/// <summary>docs/DATABASE.md, 4.4.</summary>
public sealed class ProjectStatusConfiguration : IEntityTypeConfiguration<ProjectStatus>
{
    public const string Table = "project_status";

    public void Configure(EntityTypeBuilder<ProjectStatus> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "tracker_category"), EnumColumns.CheckSql<TrackerCategory>("tracker_category"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "role"), EnumColumns.CheckSql<StatusRole>("role"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "role_source"), EnumColumns.CheckSql<RoleSource>("role_source"));
        });

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();

        builder.Property(s => s.ProjectId).IsRequired();
        builder.Property(s => s.ExternalStatusId).IsRequired();
        builder.Property(s => s.Name).IsRequired();
        builder.Property(s => s.TrackerCategory).HasSnakeCaseEnum().IsRequired();

        // The sentinel is the default itself, so that the CLR default (in_work) is still written explicitly.
        builder.Property(s => s.Role).HasSnakeCaseEnum().IsRequired().HasDefaultValue(StatusRole.NotCounted).HasSentinel(StatusRole.NotCounted);
        builder.Property(s => s.RoleSource).HasSnakeCaseEnum().IsRequired().HasDefaultValue(RoleSource.Auto).HasSentinel(RoleSource.Auto);
        builder.Property(s => s.InWorkflow).IsRequired().HasDefaultValue(true).HasSentinel(true);

        builder.Property(s => s.Position);
        builder.Property(s => s.FirstSeenAt).IsRequired();

        builder.HasIndex(s => new { s.ProjectId, s.ExternalStatusId }).HasDatabaseName("ux_project_status_project_external_status").IsUnique();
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
