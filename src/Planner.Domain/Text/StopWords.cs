using System.Collections.Frozen;

namespace Planner.Domain.Text;

/// <summary>The stop words of <see cref="Tokenizer"/>: English and Ukrainian function words. Part of tokenizer version 1.</summary>
public static class StopWords
{
    private static readonly string[] Words =
    [
        // English
        "a", "an", "and", "are", "as", "at", "be", "by", "for", "from", "has", "have", "i", "in", "is", "it", "its",
        "of", "on", "or", "that", "the", "this", "to", "was", "were", "will", "with",

        // Ukrainian
        "а", "або", "але", "б", "в", "вона", "вони", "воно", "він", "для", "до", "ж", "же", "з", "й", "його", "на",
        "не", "ні", "по", "та", "то", "у", "це", "цей", "ця", "ці", "чи", "що", "як", "і", "із",
    ];

    private static readonly FrozenSet<string> Lookup = Words.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlyList<string> All => Words;

    /// <summary>Whether the (already lower-cased) token is a stop word.</summary>
    public static bool Contains(string token) => Lookup.Contains(token);
}
