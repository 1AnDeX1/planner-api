using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Infrastructure.Persistence.Conversions;

namespace Planner.Infrastructure.Persistence.Json;

// The jsonb columns of the forecast tables (docs/DATABASE.md, 4.11 and 4.12). Their form is fixed by the document; the domain types stay
// free of serializer details. Each column has an explicit converter and comparer: the default mapping of a JSON document would let EF
// compare by reference and miss changes.

internal sealed record MethodEstimateJson(double P50Minutes, double Sigma, double? NEff);

internal sealed record ForecastBreakdownJson(MethodEstimateJson MethodA, MethodEstimateJson? MethodB, double Kappa, double? TauDays)
{
    public static ForecastBreakdownJson From(ForecastBreakdown breakdown) => new(
        new MethodEstimateJson(breakdown.MethodA.P50Minutes, breakdown.MethodA.Sigma, breakdown.MethodA.NEff),
        breakdown.MethodB is { } b ? new MethodEstimateJson(b.P50Minutes, b.Sigma, b.NEff) : null,
        breakdown.Kappa,
        breakdown.TauDays);

    public ForecastBreakdown ToDomain() => new(
        new MethodEstimate(MethodA.P50Minutes, MethodA.Sigma, MethodA.NEff),
        MethodB is { } b ? new MethodEstimate(b.P50Minutes, b.Sigma, b.NEff) : null,
        Kappa,
        TauDays);
}

internal sealed record PreviousResultJson(
    int Revision,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes,
    string? RiskLevel,
    double? ExceedProbability,
    string? Source)
{
    public static PreviousResultJson From(PreviousResult previous) => new(
        previous.Revision,
        previous.P15Minutes,
        previous.P50Minutes,
        previous.P85Minutes,
        previous.RiskLevel is { } level ? DatabaseEnums.ToDatabase(level) : null,
        previous.ExceedProbability,
        previous.Source is { } source ? DatabaseEnums.ToDatabase(source) : null);

    public PreviousResult ToDomain() => new(
        Revision,
        P15Minutes,
        P50Minutes,
        P85Minutes,
        RiskLevel is null ? null : DatabaseEnums.FromDatabase<RiskLevel>(RiskLevel),
        ExceedProbability,
        Source is null ? null : DatabaseEnums.FromDatabase<ForecastSource>(Source));
}

/// <summary>The codes are the camelCase ones of the API (contract C12).</summary>
internal sealed record SimilarityReasonJson(string Code, string? Value)
{
    public static SimilarityReasonJson From(SimilarityReason reason)
        => new(JsonNamingPolicy.CamelCase.ConvertName(reason.Code.ToString()), reason.Value);

    public SimilarityReason ToDomain()
        => new(Enum.Parse<SimilarityReasonCode>(Code, ignoreCase: true), Value);
}

internal sealed record FeatureContributionJson(double? Type, double? Labels, double? Components, double? Complexity, double? Text)
{
    public static FeatureContributionJson From(FeatureContribution c) => new(c.Type, c.Labels, c.Components, c.Complexity, c.Text);

    public FeatureContribution ToDomain() => new(Type, Labels, Components, Complexity, Text);
}

internal static class ForecastJsonColumns
{
    private static readonly ValueConverter<ForecastBreakdown?, string> BreakdownConverter = new(
        value => JsonColumn.Serialize(ForecastBreakdownJson.From(value!)),
        json => JsonColumn.Deserialize<ForecastBreakdownJson>(json).ToDomain());

    private static readonly ValueConverter<PreviousResult?, string> PreviousResultConverter = new(
        value => JsonColumn.Serialize(PreviousResultJson.From(value!)),
        json => JsonColumn.Deserialize<PreviousResultJson>(json).ToDomain());

    private static readonly ValueConverter<FeatureContribution?, string> ContributionConverter = new(
        value => JsonColumn.Serialize(FeatureContributionJson.From(value!)),
        json => JsonColumn.Deserialize<FeatureContributionJson>(json).ToDomain());

    private static readonly ValueConverter<IReadOnlyList<SimilarityReason>, string> WhySimilarConverter = new(
        value => JsonColumn.Serialize(value.Select(SimilarityReasonJson.From).ToArray()),
        json => JsonColumn.Deserialize<SimilarityReasonJson[]>(json).Select(item => item.ToDomain()).ToArray());

    private static readonly ValueComparer<IReadOnlyList<SimilarityReason>> WhySimilarComparer = new(
        (left, right) => left!.SequenceEqual(right!),
        value => value.Count,
        value => value.ToArray());

    public static PropertyBuilder<ForecastBreakdown?> HasBreakdownColumn(this PropertyBuilder<ForecastBreakdown?> property)
        => property.HasConversion(BreakdownConverter, ImmutableComparer<ForecastBreakdown>()).HasColumnType("jsonb");

    public static PropertyBuilder<PreviousResult?> HasPreviousResultColumn(this PropertyBuilder<PreviousResult?> property)
        => property.HasConversion(PreviousResultConverter, ImmutableComparer<PreviousResult>()).HasColumnType("jsonb");

    public static PropertyBuilder<FeatureContribution?> HasContributionColumn(this PropertyBuilder<FeatureContribution?> property)
        => property.HasConversion(ContributionConverter, ImmutableComparer<FeatureContribution>()).HasColumnType("jsonb");

    public static PropertyBuilder<IReadOnlyList<SimilarityReason>> HasWhySimilarColumn(this PropertyBuilder<IReadOnlyList<SimilarityReason>> property)
        => property.HasConversion(WhySimilarConverter, WhySimilarComparer).HasColumnType("jsonb");

    // The values are immutable records, so the snapshot is the instance itself and equality is the structural one.
    private static ValueComparer<T?> ImmutableComparer<T>()
        where T : class
        => new((left, right) => Equals(left, right), value => value == null ? 0 : value.GetHashCode(), value => value);
}
