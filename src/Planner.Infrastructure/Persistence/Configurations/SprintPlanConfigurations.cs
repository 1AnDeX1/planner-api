using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using Planner.Domain.Sprints;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.Persistence.Conversions;
using Planner.Infrastructure.Persistence.Json;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>docs/DATABASE.md, 4.14. The items are part of the aggregate.</summary>
public sealed class SprintPlanConfiguration : IEntityTypeConfiguration<SprintPlan>
{
    public const string Table = "sprint_plan";

    /// <summary>One plan of a name per user and project.</summary>
    public const string NameIndex = "ux_sprint_plan_project_owner_name";

    public void Configure(EntityTypeBuilder<SprintPlan> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "capacity_minutes"), "capacity_minutes > 0");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "confidence"), "confidence IN (0.5, 0.7, 0.85, 0.95)");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "iterations"), "iterations BETWEEN 2000 AND 50000");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();

        builder.Property(p => p.ProjectId).IsRequired();
        builder.Property(p => p.OwnerUserId).IsRequired();
        builder.Property(p => p.Name).IsRequired();
        builder.Property(p => p.CapacityMinutes).IsRequired();
        builder.Property(p => p.Confidence).IsRequired();
        builder.Property(p => p.Iterations).IsRequired();
        builder.Property(p => p.Seed).IsRequired();
        builder.Property(p => p.InputHash).HasColumnName("params_hash").HasColumnType("character(64)").IsRequired();
        builder.Property(p => p.Result).HasSprintPlanResultColumn().IsRequired();
        builder.Property(p => p.ComputedAt).IsRequired();
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.UpdatedAt).IsRequired();
        builder.Ignore(p => p.ForecastIds);
        builder.Ignore(p => p.Settings);

        builder.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        // A plan goes with its project and with its owner: nobody else may ever see it.
        builder.HasOne<Project>().WithMany().HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.OwnerUserId).OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(p => p.Items).WithOne().HasForeignKey(i => i.PlanId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Items).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(p => new { p.ProjectId, p.OwnerUserId, p.Name }).HasDatabaseName(NameIndex).IsUnique();
        builder.HasIndex(p => p.OwnerUserId).HasDatabaseName("ix_sprint_plan_owner_user_id");
    }
}

/// <summary>docs/DATABASE.md, 4.14. The key is <c>(plan_id, prediction_id)</c>; the position is unique within a plan.</summary>
public sealed class SprintPlanItemConfiguration : IEntityTypeConfiguration<SprintPlanItem>
{
    public const string Table = "sprint_plan_item";

    public const string KeyName = "pk_sprint_plan_item";

    public const string PositionIndex = "ux_sprint_plan_item_plan_position";

    public void Configure(EntityTypeBuilder<SprintPlanItem> builder)
    {
        builder.ToTable(Table, table => table.HasCheckConstraint(EnumColumns.CheckName(Table, "position"), "position >= 1"));

        builder.HasKey(i => new { i.PlanId, i.PredictionId }).HasName(KeyName);

        builder.Property(i => i.Position).IsRequired();

        builder.HasOne<Prediction>().WithMany().HasForeignKey(i => i.PredictionId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(i => new { i.PlanId, i.Position }).HasDatabaseName(PositionIndex).IsUnique();
        builder.HasIndex(i => i.PredictionId).HasDatabaseName("ix_sprint_plan_item_prediction_id");
    }
}
