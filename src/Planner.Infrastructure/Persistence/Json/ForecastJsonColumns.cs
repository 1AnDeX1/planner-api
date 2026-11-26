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

internal sealed record BlockSimilarityJson(double Text, double Labels, double Area)
{
    public static BlockSimilarityJson From(BlockSimilarity similarity) => new(similarity.Text, similarity.Labels, similarity.Area);

    public BlockSimilarity ToDomain() => new(Text, Labels, Area);
}

internal static class ForecastJsonColumns
{
    private static readonly ValueConverter<PreviousResult?, string> PreviousResultConverter = new(
        value => JsonColumn.Serialize(PreviousResultJson.From(value!)),
        json => JsonColumn.Deserialize<PreviousResultJson>(json).ToDomain());

    // The earlier engine stored a list of reasons here; such a value reads as "no cosines" (null) and the row stays readable.
    private static readonly ValueConverter<BlockSimilarity?, string> WhySimilarConverter = new(
        value => JsonColumn.Serialize(BlockSimilarityJson.From(value!)),
        json => ReadWhySimilar(json));

    public static PropertyBuilder<PreviousResult?> HasPreviousResultColumn(this PropertyBuilder<PreviousResult?> property)
        => property.HasConversion(PreviousResultConverter, ImmutableComparer<PreviousResult>()).HasColumnType("jsonb");

    public static PropertyBuilder<BlockSimilarity?> HasWhySimilarColumn(this PropertyBuilder<BlockSimilarity?> property)
        => property.HasConversion(WhySimilarConverter, ImmutableComparer<BlockSimilarity>()).HasColumnType("jsonb");

    private static BlockSimilarity? ReadWhySimilar(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object
            ? JsonColumn.Deserialize<BlockSimilarityJson>(json).ToDomain()
            : null;
    }

    // The values are immutable records, so the snapshot is the instance itself and equality is the structural one.
    private static ValueComparer<T?> ImmutableComparer<T>()
        where T : class
        => new((left, right) => Equals(left, right), value => value == null ? 0 : value.GetHashCode(), value => value);
}
