using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Planner.Infrastructure.Persistence.Conversions;

/// <summary>
/// Maps a read-only list of strings to a PostgreSQL <c>text[]</c> column. The domain exposes lists, not arrays, so that
/// nobody can change them in place; the comparer makes EF notice a replaced list and not a mutated array that nobody can reach.
/// </summary>
public static class TextArrayColumns
{
    private static readonly ValueConverter<IReadOnlyList<string>, string[]> Converter = new(
        value => value.ToArray(),
        array => array);

    private static readonly ValueComparer<IReadOnlyList<string>> Comparer = new(
        (left, right) => left!.SequenceEqual(right!),
        value => value.Count,
        value => value.ToArray());

    public static PropertyBuilder<IReadOnlyList<string>> HasTextArray(this PropertyBuilder<IReadOnlyList<string>> property)
        => property.HasConversion(Converter, Comparer).HasColumnType("text[]");
}
