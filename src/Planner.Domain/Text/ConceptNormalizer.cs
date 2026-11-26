using System.Text;

namespace Planner.Domain.Text;

/// <summary>
/// Normalizes the concepts a language model returns, so that the same concept written in two ways is one term: lower case, only letters, digits
/// and single spaces (anything else becomes a space), trimmed, without repeats, at most <see cref="MaxConcepts"/>. A pure function: the model's
/// answer is not trusted to be in this form even when the prompt asks for it.
/// </summary>
public static class ConceptNormalizer
{
    public const int MaxConcepts = 8;

    /// <summary>A concept longer than this is not a concept of one or two words: it is dropped.</summary>
    public const int MaxConceptLength = 60;

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(raw.Length);
        var pendingSpace = false;
        foreach (var rune in raw.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                pendingSpace = false;
                builder.Append(Rune.ToLowerInvariant(rune).ToString());
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }

    public static IReadOnlyList<string> NormalizeAll(IEnumerable<string?> raw)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(MaxConcepts);
        foreach (var item in raw)
        {
            var concept = Normalize(item);
            if (concept.Length is > 0 and <= MaxConceptLength && seen.Add(concept))
            {
                result.Add(concept);
                if (result.Count == MaxConcepts)
                {
                    break;
                }
            }
        }

        return result;
    }
}
