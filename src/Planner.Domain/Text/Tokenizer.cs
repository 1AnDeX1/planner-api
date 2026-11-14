using System.Globalization;
using System.Text;

namespace Planner.Domain.Text;

/// <summary>
/// Splits the text of an issue into the tokens its similarity is computed from. A pure function; a change of the
/// rules must bump <see cref="Version"/> (it is part of the feature version of the stored snapshot).
/// </summary>
public static class Tokenizer
{
    public const int Version = 1;

    /// <summary>Only the first tokens of a text are kept.</summary>
    public const int MaxTokens = 2000;

    private const int MinTokenLength = 2;

    /// <summary>
    /// Maximal runs of letters and decimal digits of <c>summary + "\n" + description</c>, lower-cased, at least two characters,
    /// without stop words and without stemming; repeats are kept. At most <see cref="MaxTokens"/> tokens.
    /// </summary>
    public static string[] Tokenize(string summary, string? description)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var text = summary + "\n" + (description ?? string.Empty);
        var tokens = new List<string>();
        var current = new StringBuilder();
        var currentLength = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            if (IsTokenCharacter(rune))
            {
                current.Append(rune.ToString());
                currentLength++;
                continue;
            }

            if (Flush(current, ref currentLength, tokens))
            {
                return [.. tokens];
            }
        }

        Flush(current, ref currentLength, tokens);
        return [.. tokens];
    }

    private static bool IsTokenCharacter(Rune rune)
        => Rune.IsLetter(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.DecimalDigitNumber;

    /// <summary>Completes the current token; returns whether <see cref="MaxTokens"/> is reached.</summary>
    private static bool Flush(StringBuilder current, ref int length, List<string> tokens)
    {
        if (length >= MinTokenLength)
        {
            var token = current.ToString().ToLowerInvariant();
            if (!StopWords.Contains(token))
            {
                tokens.Add(token);
            }
        }

        current.Clear();
        length = 0;
        return tokens.Count >= MaxTokens;
    }
}
