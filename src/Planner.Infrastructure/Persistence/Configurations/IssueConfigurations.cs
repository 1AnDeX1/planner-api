using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Persistence.Conversions;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>docs/DATABASE.md, 4.6 (the issue), 4.7 (its snapshot at creation) and 4.7.1 (its final features, plan 20): each a table of its own with the issue's key.</summary>
public sealed class IssueConfiguration : IEntityTypeConfiguration<Issue>
{
    public const string Table = "issue";

    /// <summary>The table of the final features (plan 20).</summary>
    public const string FinalFeaturesTable = "issue_features_final";

    public void Configure(EntityTypeBuilder<Issue> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "ineligible_reason"), EnumColumns.CheckSql<IneligibleReason>("ineligible_reason"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "snapshot_quality"), EnumColumns.CheckSql<SnapshotQuality>("snapshot_quality"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "target_source"), EnumColumns.CheckSql<TargetSource>("target_source"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "target_minutes"), "target_minutes IS NULL OR target_minutes > 0");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "target_pair"), "(target_minutes IS NULL) = (target_source IS NULL)");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "completed_is_done"), "completed_at IS NULL OR is_done");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "completion_before_created"), "NOT completion_before_created OR completed_at IS NULL");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "eligible_has_reason"), "is_eligible OR ineligible_reason IS NOT NULL");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "eligible_has_facts"), "NOT is_eligible OR (is_done AND completed_at IS NOT NULL AND target_minutes IS NOT NULL)");
        });

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();

        builder.Property(i => i.ProjectId).IsRequired();
        builder.Property(i => i.ExternalId).IsRequired();
        builder.Property(i => i.ExternalKey).IsRequired();
        builder.Property(i => i.IssueType).IsRequired();
        builder.Property(i => i.Priority);
        builder.Property(i => i.ParentExternalKey);
        builder.Property(i => i.Summary).IsRequired();
        builder.Property(i => i.Description).HasColumnName("description_plain").IsRequired().HasDefaultValue(string.Empty);
        builder.Property(i => i.Components).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        builder.Property(i => i.Labels).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        builder.Property(i => i.CreatedAt).HasColumnName("created_ext_at").IsRequired();
        builder.Property(i => i.IsDone).IsRequired().HasDefaultValue(false);
        builder.Property(i => i.CompletedAt);
        builder.Property(i => i.CompletionBeforeCreated).IsRequired().HasDefaultValue(false);
        builder.Property(i => i.Resolution);
        builder.Property(i => i.OriginalEstimateMinutes);
        builder.Property(i => i.StoryPoints).HasPrecision(7, 2);
        builder.Property(i => i.TimeSpentMinutes);
        builder.Property(i => i.PrimaryPersonId);
        builder.Property(i => i.TargetMinutes);
        builder.Property(i => i.TargetSource).HasConversion(new SnakeCaseEnumConverter<TargetSource>()).HasColumnType("text");
        builder.Property(i => i.IsEligible).IsRequired().HasDefaultValue(false);
        builder.Property(i => i.IneligibleReason).HasConversion(new SnakeCaseEnumConverter<IneligibleReason>()).HasColumnType("text");
        builder.Property(i => i.SnapshotQuality).HasSnakeCaseEnum().IsRequired().HasDefaultValue(SnapshotQuality.Unknown).HasSentinel(SnapshotQuality.Unknown);
        builder.Property(i => i.DeletedInTracker).IsRequired().HasDefaultValue(false);
        builder.Property(i => i.ExternalUpdatedAt).IsRequired();
        builder.Property(i => i.LastSyncedAt).IsRequired();
        builder.Property(i => i.Url).IsRequired();

        builder.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.HasOne<Project>().WithMany().HasForeignKey(i => i.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<TrackerPerson>().WithMany().HasForeignKey(i => i.PrimaryPersonId).OnDelete(DeleteBehavior.SetNull);


        builder.OwnsOne(i => i.Features, ConfigureFeatures);
        builder.OwnsOne(i => i.FinalFeatures, ConfigureFinalFeatures);

        builder.HasIndex(i => new { i.ProjectId, i.ExternalId }).HasDatabaseName("ux_issue_project_external_id").IsUnique();

        // The history of a project for forecasts (docs/DATABASE.md, section 6, query 1): eligible issues, newest first.
        builder.HasIndex(i => new { i.ProjectId, i.CompletedAt })
            .HasDatabaseName("ix_issue_eligible_completed")
            .IsDescending(false, true)
            .HasFilter("is_eligible AND NOT deleted_in_tracker");
        builder.HasIndex(i => new { i.ProjectId, i.IssueType })
            .HasDatabaseName("ix_issue_eligible_type")
            .HasFilter("is_eligible");
        builder.HasIndex(i => new { i.ProjectId, i.ExternalKey }).HasDatabaseName("ix_issue_key");
        builder.HasIndex(i => new { i.ProjectId, i.ExternalUpdatedAt }).HasDatabaseName("ix_issue_updated");
        builder.HasIndex(i => i.PrimaryPersonId).HasDatabaseName("ix_issue_person").HasFilter("primary_person_id IS NOT NULL");

        // "Add an analog" searches the name and the key of eligible issues by similarity.
        builder.HasIndex(i => i.Summary).HasDatabaseName("ix_issue_summary_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(i => i.ExternalKey).HasDatabaseName("ix_issue_key_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
    }

    private static void ConfigureFeatures(OwnedNavigationBuilder<Issue, IssueFeatures> features)
    {
        const string table = "issue_features";

        features.ToTable(table, t =>
        {
            t.HasCheckConstraint(EnumColumns.CheckName(table, "complexity"), "complexity BETWEEN 1 AND 10");
            t.HasCheckConstraint(EnumColumns.CheckName(table, "story_points_origin"), EnumColumns.CheckSql<StoryPointsOrigin>("story_points_origin"));
        });

        // The key of the snapshot is the key of its issue. The names are fixed: the same type is owned twice since plan 20, which would
        // otherwise rename the constraints of this table.
        features.Property<Guid>("IssueId").HasColumnName("issue_id");
        features.HasKey("IssueId").HasName("pk_issue_features");
        features.WithOwner().HasForeignKey("IssueId");
        features.OwnedEntityType.FindOwnership()!.SetConstraintName("fk_issue_features_issue_id");

        features.Property(f => f.FeatureVersion).IsRequired();
        features.Property(f => f.IssueType).IsRequired();
        features.Property(f => f.Components).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.Labels).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.Summary).IsRequired();
        features.Property(f => f.Description).HasColumnName("description_plain").IsRequired().HasDefaultValue(string.Empty);
        features.Property(f => f.Tokens).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.StoryPoints).HasPrecision(7, 2);
        features.Property(f => f.StoryPointsOrigin).HasSnakeCaseEnum().IsRequired().HasDefaultValue(StoryPointsOrigin.None).HasSentinel(StoryPointsOrigin.None);
        features.Property(f => f.Complexity).HasConversion<short>();
        features.Property(f => f.ComplexityMappingVersion).IsRequired().HasDefaultValue(0);
        features.Property(f => f.BuiltAt).IsRequired();
        features.Property(f => f.Concepts!).HasTextArray();
        features.Property(f => f.ConceptsVersion);
        features.Property(f => f.ConceptsBuiltAt);

        features.HasIndex(f => f.Components).HasDatabaseName("ix_issue_features_components").HasMethod("gin");
        features.HasIndex(f => f.Labels).HasDatabaseName("ix_issue_features_labels").HasMethod("gin");
        features.HasIndex(f => f.IssueType).HasDatabaseName("ix_issue_features_issue_type");
        features.HasIndex(f => f.ComplexityMappingVersion).HasDatabaseName("ix_issue_features_complexity_mapping_version");
    }

    /// <summary>The final variant (plan 20): the same type as the snapshot, without the story points and the complexity the forecast does not read.</summary>
    private static void ConfigureFinalFeatures(OwnedNavigationBuilder<Issue, IssueFeatures> features)
    {
        features.ToTable(FinalFeaturesTable);

        features.Property<Guid>("IssueId").HasColumnName("issue_id");
        features.HasKey("IssueId").HasName("pk_issue_features_final");
        features.WithOwner().HasForeignKey("IssueId");
        features.OwnedEntityType.FindOwnership()!.SetConstraintName("fk_issue_features_final_issue_id");

        features.Property(f => f.FeatureVersion).IsRequired();
        features.Property(f => f.IssueType).IsRequired();
        features.Property(f => f.Components).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.Labels).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.Summary).IsRequired();
        features.Property(f => f.Description).HasColumnName("description_plain").IsRequired().HasDefaultValue(string.Empty);
        features.Property(f => f.Tokens).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.BuiltAt).IsRequired();
        features.Property(f => f.Concepts!).HasTextArray();
        features.Property(f => f.ConceptsVersion);
        features.Property(f => f.ConceptsBuiltAt);

        features.Ignore(f => f.StoryPoints);
        features.Ignore(f => f.StoryPointsOrigin);
        features.Ignore(f => f.Complexity);
        features.Ignore(f => f.ComplexityMappingVersion);
    }
}
