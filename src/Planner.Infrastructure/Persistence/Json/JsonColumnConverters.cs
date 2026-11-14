using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Json;

/// <summary>
/// Value converters and comparers of the jsonb columns. The comparers are required: without them EF compares
/// by reference and silently misses (or invents) changes to the value objects.
/// </summary>
internal static class JsonColumns
{
    private static readonly ValueConverter<WorkCalendar, string> WorkCalendarConverter = new(
        value => JsonColumn.Serialize(WorkCalendarJson.From(value)),
        json => JsonColumn.Deserialize<WorkCalendarJson>(json).ToDomain());

    private static readonly ValueConverter<ForecastParameters, string> ForecastParametersConverter = new(
        value => JsonColumn.Serialize(ForecastParametersJson.From(value)),
        json => JsonColumn.Deserialize<ForecastParametersJson>(json).ToDomain());

    private static readonly ValueConverter<EligibilitySettings, string> EligibilitySettingsConverter = new(
        value => JsonColumn.Serialize(EligibilitySettingsJson.From(value)),
        json => JsonColumn.Deserialize<EligibilitySettingsJson>(json).ToDomain());

    private static readonly ValueConverter<ComplexityMapping, string> ComplexityMappingConverter = new(
        value => JsonColumn.Serialize(ComplexityMappingJson.From(value)),
        json => JsonColumn.Deserialize<ComplexityMappingJson>(json).ToDomain());

    private static readonly ValueConverter<IReadOnlyDictionary<string, string>, string> TrackerSettingsConverter = new(
        value => JsonColumn.Serialize(value),
        json => JsonColumn.Deserialize<Dictionary<string, string>>(json));

    private static readonly ValueConverter<IReadOnlyDictionary<string, object?>?, string> AuditDetailsConverter = new(
        value => JsonColumn.Serialize(value),
        json => JsonColumn.Deserialize<Dictionary<string, object?>>(json));

    public static PropertyBuilder<WorkCalendar> HasJsonColumn(this PropertyBuilder<WorkCalendar> property)
        => property.HasConversion(WorkCalendarConverter, ImmutableComparer<WorkCalendar>()).HasColumnType("jsonb");

    public static PropertyBuilder<ForecastParameters> HasJsonColumn(this PropertyBuilder<ForecastParameters> property)
        => property.HasConversion(ForecastParametersConverter, ImmutableComparer<ForecastParameters>()).HasColumnType("jsonb");

    public static PropertyBuilder<EligibilitySettings> HasJsonColumn(this PropertyBuilder<EligibilitySettings> property)
        => property.HasConversion(EligibilitySettingsConverter, ImmutableComparer<EligibilitySettings>()).HasColumnType("jsonb");

    public static PropertyBuilder<ComplexityMapping> HasJsonColumn(this PropertyBuilder<ComplexityMapping> property)
        => property.HasConversion(ComplexityMappingConverter, ImmutableComparer<ComplexityMapping>()).HasColumnType("jsonb");

    public static PropertyBuilder<IReadOnlyDictionary<string, string>> HasJsonColumn(this PropertyBuilder<IReadOnlyDictionary<string, string>> property)
        => property.HasConversion(
                TrackerSettingsConverter,
                new ValueComparer<IReadOnlyDictionary<string, string>>(
                    (left, right) => left!.Count == right!.Count && !left.Except(right).Any(),
                    value => value.Count,
                    value => new Dictionary<string, string>(value)))
            .HasColumnType("jsonb");

    public static PropertyBuilder<IReadOnlyDictionary<string, object?>?> HasJsonColumn(this PropertyBuilder<IReadOnlyDictionary<string, object?>?> property)
        => property.HasConversion(
                AuditDetailsConverter,
                // Audit rows are never updated, so reference equality is enough.
                new ValueComparer<IReadOnlyDictionary<string, object?>?>(
                    (left, right) => ReferenceEquals(left, right),
                    value => value == null ? 0 : value.GetHashCode(),
                    value => value))
            .HasColumnType("jsonb");

    // Value objects are immutable, so the snapshot is the instance itself and equality is the structural one.
    private static ValueComparer<T> ImmutableComparer<T>()
        where T : class
        => new((left, right) => Equals(left, right), value => value.GetHashCode(), value => value);
}
