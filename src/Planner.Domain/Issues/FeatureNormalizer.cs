using Planner.Domain.Text;

namespace Planner.Domain.Issues;

/// <summary>
/// The one place where the features of an issue are normalized, for the snapshot of the history and for the request of a forecast alike,
/// so that equal strings mean the same thing on both sides of a comparison.
/// </summary>
public static class FeatureNormalizer
{
    /// <summary>Trimmed and lower-cased; a blank value is no type (null).</summary>
    public static string? NormalizeType(string? raw)
    {
        var type = raw?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(type) ? null : type;
    }

    /// <summary>Trimmed and lower-cased values without blanks and duplicates, compared by ordinal comparison.</summary>
    public static IReadOnlySet<string> NormalizeSet(IEnumerable<string>? raw)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (raw is null)
        {
            return set;
        }

        foreach (var value in raw)
        {
            var normalized = value?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(normalized))
            {
                set.Add(normalized);
            }
        }

        return set;
    }

    /// <summary>The distinct tokens of the title and the description (<see cref="Tokenizer"/> keeps repeats; similarity does not need them).</summary>
    public static IReadOnlySet<string> DistinctTokens(string title, string? description)
        => new HashSet<string>(Tokenizer.Tokenize(title, description), StringComparer.Ordinal);
}
