using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Persistence.Conversions;
using Planner.Infrastructure.Persistence.Rows;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>docs/DATABASE.md, 4.6 (the issue) and 4.7 (its snapshot, a table of its own with the issue's key). Intervals are part of the aggregate.</summary>
public sealed class IssueConfiguration : IEntityTypeConfiguration<Issue>
{
    public const string Table = "issue";

    public void Configure(EntityTypeBuilder<Issue> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "ineligible_reason"), EnumColumns.CheckSql<IneligibleReason>("ineligible_reason"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "snapshot_quality"), EnumColumns.CheckSql<SnapshotQuality>("snapshot_quality"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "active_minutes"), "active_minutes >= 0");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "eligible_has_reason"), "is_eligible OR ineligible_reason IS NOT NULL");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "eligible_has_facts"), "NOT is_eligible OR (completed_at IS NOT NULL AND active_minutes IS NOT NULL)");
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
        builder.Property(i => i.CompletedAt);
        builder.Property(i => i.Resolution);
        builder.Property(i => i.FinalStatusId);
        builder.Property(i => i.OriginalEstimateMinutes);
        builder.Property(i => i.StoryPoints).HasPrecision(7, 2);
        builder.Property(i => i.TimeSpentMinutes);
        builder.Property(i => i.PrimaryPersonId);
        builder.Property(i => i.ActiveMinutes);
        builder.Property(i => i.Episodes).HasConversion<short>();
        builder.Property(i => i.Reopened).IsRequired().HasDefaultValue(false);
        builder.Property(i => i.ActiveTimeMappingVersion);
        builder.Property(i => i.IsEligible).IsRequired().HasDefaultValue(false);
        builder.Property(i => i.IneligibleReason).HasConversion(new SnakeCaseEnumConverter<IneligibleReason>()).HasColumnType("text");
        builder.Property(i => i.SnapshotQuality).HasSnakeCaseEnum().IsRequired().HasDefaultValue(SnapshotQuality.Unknown).HasSentinel(SnapshotQuality.Unknown);
        builder.Property(i => i.DeletedInTracker).IsRequired().HasDefaultValue(false);
        builder.Property(i => i.ExternalUpdatedAt).IsRequired();
        builder.Property(i => i.LastSyncedAt).IsRequired();
        builder.Property(i => i.Url).IsRequired();

        builder.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        builder.HasOne<Project>().WithMany().HasForeignKey(i => i.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ProjectStatus>().WithMany().HasForeignKey(i => i.FinalStatusId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<TrackerPerson>().WithMany().HasForeignKey(i => i.PrimaryPersonId).OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(i => i.Intervals).WithOne().HasForeignKey(interval => interval.IssueId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(i => i.Intervals).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.OwnsOne(i => i.Features, ConfigureFeatures);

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
        builder.HasIndex(i => new { i.ProjectId, i.ActiveTimeMappingVersion }).HasDatabaseName("ix_issue_mapping_version");
        builder.HasIndex(i => i.PrimaryPersonId).HasDatabaseName("ix_issue_person").HasFilter("primary_person_id IS NOT NULL");

        // "Add an analog" searches the name and the key of eligible issues by similarity.
        builder.HasIndex(i => i.Summary).HasDatabaseName("ix_issue_summary_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
        builder.HasIndex(i => i.ExternalKey).HasDatabaseName("ix_issue_key_trgm").HasMethod("gin").HasOperators("gin_trgm_ops");
    }

    private static void ConfigureFeatures(OwnedNavigationBuilder<Issue, IssueFeatures> features)
    {
        const string table = "issue_features";

        features.ToTable(table, t => t.HasCheckConstraint(EnumColumns.CheckName(table, "complexity"), "complexity BETWEEN 1 AND 10"));

        // The key of the snapshot is the key of its issue.
        features.Property<Guid>("IssueId").HasColumnName("issue_id");
        features.HasKey("IssueId");
        features.WithOwner().HasForeignKey("IssueId");

        features.Property(f => f.FeatureVersion).IsRequired();
        features.Property(f => f.IssueType).IsRequired();
        features.Property(f => f.Components).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.Labels).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.Summary).IsRequired();
        features.Property(f => f.Description).HasColumnName("description_plain").IsRequired().HasDefaultValue(string.Empty);
        features.Property(f => f.Tokens).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        features.Property(f => f.StoryPoints).HasPrecision(7, 2);
        features.Property(f => f.Complexity).HasConversion<short>();
        features.Property(f => f.ComplexityMappingVersion).IsRequired().HasDefaultValue(0);
        features.Property(f => f.BuiltAt).IsRequired();

        features.HasIndex(f => f.Components).HasDatabaseName("ix_issue_features_components").HasMethod("gin");
        features.HasIndex(f => f.Labels).HasDatabaseName("ix_issue_features_labels").HasMethod("gin");
        features.HasIndex(f => f.IssueType).HasDatabaseName("ix_issue_features_issue_type");
        features.HasIndex(f => f.ComplexityMappingVersion).HasDatabaseName("ix_issue_features_complexity_mapping_version");
    }
}

/// <summary>docs/DATABASE.md, 4.8. Stored without a role: the role is read from the status.</summary>
public sealed class StatusIntervalConfiguration : IEntityTypeConfiguration<StatusInterval>
{
    public const string Table = "status_interval";

    public void Configure(EntityTypeBuilder<StatusInterval> builder)
    {
        builder.ToTable(Table, table => table.HasCheckConstraint(EnumColumns.CheckName(Table, "end_after_start"), "end_at IS NULL OR end_at > start_at"));

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();

        builder.Property(i => i.IssueId).IsRequired();
        builder.Property(i => i.Seq).HasConversion<short>().IsRequired();
        builder.Property(i => i.ProjectStatusId).IsRequired();
        builder.Property(i => i.StartAt).IsRequired();
        builder.Property(i => i.EndAt);
        builder.Property(i => i.PersonId);

        // A status that the history of an issue refers to cannot be deleted. The migration makes this constraint deferred
        // (EF cannot express it): see P04_Issues for why neither RESTRICT nor NO ACTION would let a whole project be deleted.
        builder.HasOne<ProjectStatus>().WithMany().HasForeignKey(i => i.ProjectStatusId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<TrackerPerson>().WithMany().HasForeignKey(i => i.PersonId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(i => new { i.IssueId, i.Seq }).HasDatabaseName("ux_status_interval_issue_seq").IsUnique();
        builder.HasIndex(i => new { i.IssueId, i.StartAt }).HasDatabaseName("ix_status_interval_issue_start");
        builder.HasIndex(i => i.ProjectStatusId).HasDatabaseName("ix_status_interval_project_status_id");
    }
}

/// <summary>docs/DATABASE.md, 4.9. The key of the row is the key of its issue.</summary>
public sealed class IssueRawHistoryConfiguration : IEntityTypeConfiguration<IssueRawHistoryRow>
{
    public const string Table = "issue_raw_history";

    public void Configure(EntityTypeBuilder<IssueRawHistoryRow> builder)
    {
        builder.ToTable(Table);

        builder.HasKey(r => r.IssueId);
        builder.Property(r => r.IssueId).ValueGeneratedNever();
        builder.Property(r => r.Payload).HasColumnType("jsonb").IsRequired();
        builder.Property(r => r.SourceVersion).IsRequired();
        builder.Property(r => r.FetchedAt).IsRequired();

        builder.HasOne<Issue>().WithOne().HasForeignKey<IssueRawHistoryRow>(r => r.IssueId).OnDelete(DeleteBehavior.Cascade);
    }
}
