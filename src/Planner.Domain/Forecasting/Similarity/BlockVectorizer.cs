using Planner.Domain.Forecasting.Clustering;

namespace Planner.Domain.Forecasting.Similarity;

/// <summary>A fixed, ordered list of terms: the index of a term is its position in the ordinal order.</summary>
public sealed class Vocabulary
{
    private readonly Dictionary<string, int> _index;

    public Vocabulary(IEnumerable<string> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);

        Terms = [.. terms.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        _index = new Dictionary<string, int>(Terms.Count, StringComparer.Ordinal);
        for (var i = 0; i < Terms.Count; i++)
        {
            _index[Terms[i]] = i;
        }
    }

    public IReadOnlyList<string> Terms { get; }

    public int Size => Terms.Count;

    public bool TryGetIndex(string term, out int index) => _index.TryGetValue(term, out index);
}

/// <summary>
/// The vector of an issue is three blocks (text, labels, area), each of unit length or empty, laid side by side with the weights
/// <c>√α</c> and normalized: <c>z = (√αT·x₁, √αL·x₂, √αA·x₃) / ‖…‖</c>. Then <c>z·z' = αT·cos₁ + αL·cos₂ + αA·cos₃</c> when every block is present
/// on both sides (and the weights add up to 1); an empty block simply takes no part, and the others are rescaled to make up for it.
/// </summary>
public static class BlockVectorizer
{
    /// <summary><c>ln((N + 1) / (df + 1)) + 1</c>: always positive, and 1 for a term that every issue has.</summary>
    public static double InverseDocumentFrequency(int documents, int documentFrequency)
        => Math.Log((documents + 1.0) / (documentFrequency + 1.0)) + 1.0;

    /// <summary>
    /// The text block: the weight of a term is <c>(1 + ln f)·idf</c> for its frequency <paramref name="terms"/> (repeats count) and its
    /// inverse document frequency in <paramref name="idf"/>; terms outside the vocabulary are dropped. Normalized to unit length.
    /// </summary>
    public static SparseVector TextBlock(IEnumerable<string> terms, Vocabulary vocabulary, IReadOnlyList<double> idf)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(vocabulary);
        ArgumentNullException.ThrowIfNull(idf);

        var frequency = new SortedDictionary<int, int>();
        foreach (var term in terms)
        {
            if (vocabulary.TryGetIndex(term, out var index))
            {
                frequency[index] = frequency.GetValueOrDefault(index) + 1;
            }
        }

        var pairs = frequency.Select(pair => new KeyValuePair<int, double>(pair.Key, (1.0 + Math.Log(pair.Value)) * idf[pair.Key]));
        return SparseVector.FromPairs(pairs).Normalized();
    }

    /// <summary>A binary presence block (labels, area prefixes) over the vocabulary, normalized to unit length.</summary>
    public static SparseVector SetBlock(IEnumerable<string> items, Vocabulary vocabulary)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(vocabulary);

        var present = new SortedSet<int>();
        foreach (var item in items)
        {
            if (vocabulary.TryGetIndex(item, out var index))
            {
                present.Add(index);
            }
        }

        return SparseVector.FromPairs(present.Select(index => new KeyValuePair<int, double>(index, 1.0))).Normalized();
    }

    /// <summary>
    /// The combined vector of three blocks of unit length (or empty) that live in separate index spaces of the sizes given:
    /// the text at 0, the labels after the text, the area after the labels. A block with a zero weight is left out.
    /// </summary>
    public static SparseVector Combine(
        SparseVector text,
        SparseVector labels,
        SparseVector area,
        int textDimension,
        int labelDimension,
        double alphaText,
        double alphaLabels,
        double alphaArea)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(area);

        var parts = new List<SparseVector>(3)
        {
            text.Scaled(Math.Sqrt(alphaText)),
            labels.Scaled(Math.Sqrt(alphaLabels)).Shifted(textDimension),
            area.Scaled(Math.Sqrt(alphaArea)).Shifted(textDimension + labelDimension),
        };

        return SparseVector.Concatenate(parts).Normalized();
    }
}
