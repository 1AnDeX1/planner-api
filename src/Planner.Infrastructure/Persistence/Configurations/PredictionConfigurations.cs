using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.Persistence.Conversions;
using Planner.Infrastructure.Persistence.Json;

namespace Planner.Infrastructure.Persistence.Configurations;

/// <summary>docs/DATABASE.md, 4.11. The analogs are part of the aggregate.</summary>
public sealed class PredictionConfiguration : IEntityTypeConfiguration<Prediction>
{
    public const string Table = "prediction";

    /// <summary><c>simple</c> is the engine of the forecasts saved before plan 14; they stay readable.</summary>
    private const string EngineCheck = "engine IN ('simple', 'cluster')";

    private const string SourceCheck = "source IN ('simple', 'cluster')";

    public void Configure(EntityTypeBuilder<Prediction> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "status"), EnumColumns.CheckSql<ForecastStatus>("status"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "abstain_reason"), EnumColumns.CheckSql<AbstainReason>("abstain_reason"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "source"), SourceCheck);
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "confidence"), EnumColumns.CheckSql<Confidence>("confidence"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "risk_level"), EnumColumns.CheckSql<RiskLevel>("risk_level"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "engine"), EngineCheck);
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "text_mode"), EnumColumns.CheckSql<TextMode>("text_mode"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "text_fallback"), EnumColumns.CheckSql<TextFallbackReason>("text_fallback"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "linked_source"), EnumColumns.CheckSql<LinkSource>("linked_source"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "feature_variant"), EnumColumns.CheckSql<FeatureVariant>("feature_variant"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "cluster_size"), "cluster_size > 0");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "cluster_similarity"), "cluster_similarity BETWEEN 0 AND 1");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "user_estimate_minutes"), "user_estimate_minutes > 0");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "risk_exceed_probability"), "risk_exceed_probability BETWEEN 0 AND 1");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "revision"), "revision >= 1");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "status_p50"), "(status = 'ok') = (p50_minutes IS NOT NULL)");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "status_abstain_reason"), "(status = 'abstained') = (abstain_reason IS NOT NULL)");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "percentiles"), "p15_minutes IS NULL OR (p15_minutes <= p50_minutes AND p50_minutes <= p85_minutes)");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "sample_minutes"), "sample_minutes IS NULL OR (status = 'ok' AND cardinality(sample_minutes) = analog_count)");
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "user_actions"), "jsonb_typeof(user_actions) = 'object'");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();

        builder.Property(p => p.ProjectId).IsRequired();
        builder.Property(p => p.CreatedByUserId);
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.UpdatedAt).IsRequired();
        builder.Property(p => p.Revision).IsRequired().HasDefaultValue(1).HasSentinel(1);

        // The input.
        builder.Property(p => p.Title).IsRequired();
        builder.Property(p => p.Description);
        builder.Property(p => p.IssueType);
        builder.Property(p => p.Components).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        builder.Property(p => p.Labels).HasTextArray().IsRequired().HasDefaultValueSql("'{}'");
        builder.Property(p => p.UserEstimateMinutes);
        builder.Property(p => p.AsOf).IsRequired();

        // Filled by a later plan.
        builder.Property(p => p.LinkedExternalKey);
        builder.Property(p => p.LinkedIssueId);
        builder.Property(p => p.LinkedSource).HasSnakeCaseEnum().IsRequired().HasDefaultValue(LinkSource.Manual);
        builder.Property(p => p.ActualEffortMinutes);
        builder.Property(p => p.ActualFilledAt);

        // The result.
        builder.Property(p => p.Status).HasSnakeCaseEnum().IsRequired();
        builder.Property(p => p.AbstainReason).HasConversion(new SnakeCaseEnumConverter<AbstainReason>()).HasColumnType("text");
        // The naming convention would write p15minutes: digits do not start a new word.
        builder.Property(p => p.P15Minutes).HasColumnName("p15_minutes");
        builder.Property(p => p.P50Minutes).HasColumnName("p50_minutes");
        builder.Property(p => p.P85Minutes).HasColumnName("p85_minutes");
        builder.Property(p => p.Source).HasConversion(new SnakeCaseEnumConverter<ForecastSource>()).HasColumnType("text");
        builder.Property(p => p.Confidence).HasConversion(new SnakeCaseEnumConverter<Confidence>()).HasColumnType("text");
        builder.Property(p => p.RiskExceedProbability);
        builder.Property(p => p.RiskLevel).HasConversion(new SnakeCaseEnumConverter<RiskLevel>()).HasColumnType("text");
        builder.Property(p => p.AnalogCount).IsRequired();
        builder.Property(p => p.SampleMinutes!).HasIntArray();
        builder.Property(p => p.ClusterSize);
        builder.Property(p => p.ClusterSimilarity);
        builder.Property(p => p.ClusterMerged);
        builder.Property(p => p.TextModeUsed).HasColumnName("text_mode").HasConversion(new SnakeCaseEnumConverter<TextMode>()).HasColumnType("text");
        builder.Property(p => p.TextFallback).HasConversion(new SnakeCaseEnumConverter<TextFallbackReason>()).HasColumnType("text");
        builder.Property(p => p.Concepts!).HasTextArray();
        builder.Property(p => p.Engine).IsRequired();
        builder.Property(p => p.ModelVersion).IsRequired();
        builder.Property(p => p.Parameters).HasJsonColumn().IsRequired();
        builder.Property(p => p.ParamsHash).IsRequired();
        builder.Property(p => p.FeatureVariant).HasSnakeCaseEnum().IsRequired().HasDefaultValue(FeatureVariant.Creation);
        builder.Property(p => p.IndexVersion).IsRequired();
        builder.Property(p => p.PreviousResult).HasPreviousResultColumn();

        // The state of the author's actions; the flags of the analogs are derived from it (4.12).
        builder.Property(p => p.UserActions).HasUserActionsColumn().IsRequired().HasDefaultValueSql("""'{"excluded":[],"forced":[]}'::jsonb""");

        builder.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();

        // A forecast goes with its project; it outlives its author (the author becomes unknown) and the issue it was linked to.
        builder.HasOne<Project>().WithMany().HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(p => p.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Issue>().WithMany().HasForeignKey(p => p.LinkedIssueId).OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(p => p.Analogs).WithOne().HasForeignKey(a => a.PredictionId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(p => p.Analogs).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(p => new { p.CreatedByUserId, p.CreatedAt }).HasDatabaseName("ix_prediction_user_created").IsDescending(false, true);
        builder.HasIndex(p => new { p.ProjectId, p.CreatedAt }).HasDatabaseName("ix_prediction_project_created").IsDescending(false, true);

        // Waiting for plan 10: no migration will be needed then.
        builder.HasIndex(p => p.LinkedExternalKey).HasDatabaseName("ix_prediction_linked_external_key").HasFilter("linked_external_key IS NOT NULL");
        builder.HasIndex(p => p.LinkedIssueId).HasDatabaseName("ix_prediction_linked_issue").HasFilter("linked_issue_id IS NOT NULL");
        builder.HasIndex(p => p.ProjectId).HasDatabaseName("ix_prediction_project_with_actual").HasFilter("actual_effort_minutes IS NOT NULL");
    }
}

/// <summary>docs/DATABASE.md, 4.12. The key is <c>(prediction_id, analog_issue_id)</c>.</summary>
public sealed class PredictionAnalogConfiguration : IEntityTypeConfiguration<PredictionAnalog>
{
    public const string Table = "prediction_analog";

    public void Configure(EntityTypeBuilder<PredictionAnalog> builder)
    {
        builder.ToTable(Table, table =>
        {
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "kind"), EnumColumns.CheckSql<AnalogKind>("kind"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "target_source"), EnumColumns.CheckSql<TargetSource>("target_source"));
            table.HasCheckConstraint(EnumColumns.CheckName(Table, "exclusion_reason"), EnumColumns.CheckSql<ExclusionReason>("exclusion_reason"));
        });

        builder.HasKey(a => new { a.PredictionId, a.AnalogIssueId });

        builder.Property(a => a.Kind).HasSnakeCaseEnum().IsRequired().HasDefaultValue(AnalogKind.Analog).HasSentinel(AnalogKind.Analog);
        builder.Property(a => a.Rank).HasConversion<short>().IsRequired();
        builder.Property(a => a.Similarity);
        builder.Property(a => a.TargetMinutes).IsRequired();
        builder.Property(a => a.TargetSource).HasSnakeCaseEnum().IsRequired().HasDefaultValue(TargetSource.Worklog).HasSentinel(TargetSource.Worklog);
        builder.Property(a => a.OriginalEstimateMinutes);
        builder.Property(a => a.CompletedAt).IsRequired();

        builder.Property(a => a.ExcludedByUser).IsRequired().HasDefaultValue(false);
        builder.Property(a => a.ExclusionReason).HasConversion(new SnakeCaseEnumConverter<ExclusionReason>()).HasColumnType("text");
        builder.Property(a => a.ExclusionNote);
        builder.Property(a => a.AddedManually).IsRequired().HasDefaultValue(false);
        builder.Property(a => a.WhySimilar).HasWhySimilarColumn();

        // NO ACTION, not RESTRICT: both refuse to delete an issue that is an analog. The migration makes the constraint deferred (EF cannot
        // express it), because PostgreSQL deletes the issues of a project before the analogs that refer to them and would refuse the whole
        // project otherwise: see P07_Predictions, and P04_Issues for the same case.
        builder.HasOne<Issue>().WithMany().HasForeignKey(a => a.AnalogIssueId).OnDelete(DeleteBehavior.NoAction);

        builder.HasIndex(a => a.AnalogIssueId).HasDatabaseName("ix_prediction_analog_analog_issue_id");
    }
}
