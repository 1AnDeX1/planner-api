using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Planner.Infrastructure.Persistence.Conversions;

/// <summary>Maps a read-only list of integers to a nullable PostgreSQL <c>integer[]</c> column, the way <see cref="TextArrayColumns"/> maps texts.</summary>
public static class IntArrayColumns
{
    private static readonly ValueConverter<IReadOnlyList<int>, int[]> Converter = new(
        value => value.ToArray(),
        array => array);

    private static readonly ValueComparer<IReadOnlyList<int>> Comparer = new(
        (left, right) => left!.SequenceEqual(right!),
        value => value.Count,
        value => value.ToArray());

    public static PropertyBuilder<IReadOnlyList<int>> HasIntArray(this PropertyBuilder<IReadOnlyList<int>> property)
        => property.HasConversion(Converter, Comparer).HasColumnType("integer[]");
}
