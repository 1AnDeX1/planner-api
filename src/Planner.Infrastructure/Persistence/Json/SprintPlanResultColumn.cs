using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Sprints;
using Planner.Domain.Sprints;
using Planner.Infrastructure.Persistence.Conversions;

namespace Planner.Infrastructure.Persistence.Json;

// The jsonb column sprint_plan.result (docs/DATABASE.md, 4.14). Enumerations are written the way the database spells them (snake_case).

internal sealed record SprintItemJson(
    Guid ForecastId,
    int Position,
    int P15Minutes,
    int P50Minutes,
    int P85Minutes,
    double MeanMinutes,
    double VarianceShare,
    int SampleSize,
    string? Confidence,
    int? UserEstimateMinutes);

internal sealed record SprintExcludedJson(Guid ForecastId, int Position, string Reason, string? AbstainReason);

internal sealed record SprintPlanResultJson(
    int P15Minutes,
    int P50Minutes,
    int P85Minutes,
    double MeanMinutes,
    double FitProbability,
    int RecommendedCount,
    int? HumanEstimateSumMinutes,
    int ItemsWithHumanEstimate,
    IReadOnlyList<PrefixFit> Prefixes,
    IReadOnlyList<SprintItemJson> Items,
    IReadOnlyList<SprintExcludedJson> Excluded,
    IReadOnlyList<DistributionPoint> Distribution)
{
    public static SprintPlanResultJson From(SprintPlanResult result) => new(
        result.P15Minutes,
        result.P50Minutes,
        result.P85Minutes,
        result.MeanMinutes,
        result.FitProbability,
        result.RecommendedCount,
        result.HumanEstimateSumMinutes,
        result.ItemsWithHumanEstimate,
        result.Prefixes,
        [.. result.Items.Select(item => new SprintItemJson(
            item.ForecastId,
            item.Position,
            item.P15Minutes,
            item.P50Minutes,
            item.P85Minutes,
            item.MeanMinutes,
            item.VarianceShare,
            item.SampleSize,
            item.Confidence is { } confidence ? DatabaseEnums.ToDatabase(confidence) : null,
            item.UserEstimateMinutes))],
        [.. result.Excluded.Select(item => new SprintExcludedJson(
            item.ForecastId,
            item.Position,
            DatabaseEnums.ToDatabase(item.Reason),
            item.AbstainReason is { } reason ? DatabaseEnums.ToDatabase(reason) : null))],
        result.Distribution);

    public SprintPlanResult ToDomain() => new(
        P15Minutes,
        P50Minutes,
        P85Minutes,
        MeanMinutes,
        FitProbability,
        RecommendedCount,
        HumanEstimateSumMinutes,
        ItemsWithHumanEstimate,
        Prefixes,
        [.. Items.Select(item => new SprintItemResult(
            item.ForecastId,
            item.Position,
            item.P15Minutes,
            item.P50Minutes,
            item.P85Minutes,
            item.MeanMinutes,
            item.VarianceShare,
            item.SampleSize,
            item.Confidence is null ? null : DatabaseEnums.FromDatabase<Confidence>(item.Confidence),
            item.UserEstimateMinutes))],
        [.. Excluded.Select(item => new SprintExcludedItem(
            item.ForecastId,
            item.Position,
            DatabaseEnums.FromDatabase<SprintExclusionReason>(item.Reason),
            item.AbstainReason is null ? null : DatabaseEnums.FromDatabase<AbstainReason>(item.AbstainReason)))],
        Distribution);
}

internal static class SprintPlanResultColumn
{
    private static readonly ValueConverter<SprintPlanResult, string> Converter = new(
        value => JsonColumn.Serialize(SprintPlanResultJson.From(value)),
        json => JsonColumn.Deserialize<SprintPlanResultJson>(json).ToDomain());

    // A result is replaced as a whole and never changed in place, so the snapshot is the instance itself.
    private static readonly ValueComparer<SprintPlanResult> Comparer = new(
        (left, right) => ReferenceEquals(left, right),
        value => value.GetHashCode(),
        value => value);

    public static PropertyBuilder<SprintPlanResult> HasSprintPlanResultColumn(this PropertyBuilder<SprintPlanResult> property)
        => property.HasConversion(Converter, Comparer).HasColumnType("jsonb");
}
