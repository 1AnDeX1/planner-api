using Planner.Domain.Forecasting.Clustering;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Similarity;

namespace Planner.Domain.Forecasting.Engines;

/// <summary>The three blocks of an issue, each of unit length or empty.</summary>
public sealed record BlockVectors(SparseVector Text, SparseVector Labels, SparseVector Area)
{
    /// <summary>The cosines of the blocks against another issue; an empty block on either side gives 0.</summary>
    public BlockSimilarity Against(BlockVectors other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return new BlockSimilarity(
            Cosine.OfUnit(Text, other.Text),
            Cosine.OfUnit(Labels, other.Labels),
            Cosine.OfUnit(Area, other.Area));
    }
}

/// <summary>A usable issue of the model with its vector. The vector is zero when the issue has no text, labels or area.</summary>
public sealed record ModelIssue(HistoricalIssue Issue, BlockVectors Blocks, SparseVector Vector);

/// <summary>A cluster of one type: its centre (a unit vector) and the indices of its issues in <see cref="TypeModel.Issues"/>.</summary>
public sealed record ModelCluster(int Index, SparseVector Center, IReadOnlyList<int> Members);

/// <summary>
/// The usable issues of one type and their clusters. <see cref="SilhouetteByK"/> and <see cref="ObjectiveTrace"/> are for diagnostics and tests:
/// the mean silhouette of every K tried, and <c>J</c> after every update of the centres in the final run.
/// </summary>
public sealed class TypeModel
{
    private readonly Dictionary<Guid, int> _indexById;

    public TypeModel(
        string type,
        IReadOnlyList<ModelIssue> issues,
        IReadOnlyList<ModelCluster> clusters,
        IReadOnlyDictionary<int, double> silhouetteByK,
        IReadOnlyList<double> objectiveTrace)
    {
        Type = type;
        Issues = issues;
        Clusters = clusters;
        SilhouetteByK = silhouetteByK;
        ObjectiveTrace = objectiveTrace;
        _indexById = issues.Select((issue, index) => (issue.Issue.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
    }

    public string Type { get; }

    /// <summary>Every usable issue of the type, by key (ordinal) and id, zero vectors included.</summary>
    public IReadOnlyList<ModelIssue> Issues { get; }

    /// <summary>Empty when no issue of the type has a vector; one cluster when there are fewer than <c>nCl</c> such issues.</summary>
    public IReadOnlyList<ModelCluster> Clusters { get; }

    public int K => Clusters.Count;

    public IReadOnlyDictionary<int, double> SilhouetteByK { get; }

    public IReadOnlyList<double> ObjectiveTrace { get; }

    public ModelIssue? Find(Guid id) => _indexById.TryGetValue(id, out var index) ? Issues[index] : null;
}

/// <summary>
/// The model of the clusters of similar tasks: a deterministic function of the history, the parameters and the moment of the forecast
/// (see <see cref="ClusterModelBuilder"/>). Immutable and shared between requests.
/// </summary>
public sealed class ClusterModel
{
    private readonly Vocabulary _textVocabulary;
    private readonly Vocabulary _labelVocabulary;
    private readonly Vocabulary _areaVocabulary;
    private readonly IReadOnlyList<double> _idf;

    internal ClusterModel(
        TextMode textModeUsed,
        TextFallbackReason? fallbackReason,
        DateTimeOffset asOf,
        DateTimeOffset? newestCompletedAt,
        int usableCount,
        double alphaText,
        double alphaLabels,
        double alphaArea,
        Vocabulary textVocabulary,
        Vocabulary labelVocabulary,
        Vocabulary areaVocabulary,
        IReadOnlyList<double> idf,
        IReadOnlyDictionary<string, TypeModel> types)
    {
        TextModeUsed = textModeUsed;
        FallbackReason = fallbackReason;
        AsOf = asOf;
        NewestCompletedAt = newestCompletedAt;
        UsableCount = usableCount;
        AlphaText = alphaText;
        AlphaLabels = alphaLabels;
        AlphaArea = alphaArea;
        _textVocabulary = textVocabulary;
        _labelVocabulary = labelVocabulary;
        _areaVocabulary = areaVocabulary;
        _idf = idf;
        Types = types;
    }

    /// <summary>The space the text is compared in. A request must be vectorized in the same one.</summary>
    public TextMode TextModeUsed { get; }

    /// <summary>Set to <see cref="TextFallbackReason.IndexIncomplete"/> when <c>claude</c> was asked for and the concepts were not there for enough issues.</summary>
    public TextFallbackReason? FallbackReason { get; }

    /// <summary>Only issues completed strictly before this moment are in the model.</summary>
    public DateTimeOffset AsOf { get; }

    /// <summary>The completion time of the newest issue in the model; null for an empty model.</summary>
    public DateTimeOffset? NewestCompletedAt { get; }

    /// <summary>The usable issues of all types (the <c>N</c> of the inverse document frequency).</summary>
    public int UsableCount { get; }

    public double AlphaText { get; }

    public double AlphaLabels { get; }

    public double AlphaArea { get; }

    public IReadOnlyDictionary<string, TypeModel> Types { get; }

    public int Dimension => _textVocabulary.Size + _labelVocabulary.Size + _areaVocabulary.Size;

    /// <summary>
    /// The vector of an issue in the space of this model. The text is the words (repeats kept) in the mode <c>words</c> and the concepts in the
    /// mode <c>claude</c>; terms the model has not seen are dropped. <paramref name="concepts"/> is required in the mode <c>claude</c>.
    /// </summary>
    public (BlockVectors Blocks, SparseVector Vector) Vectorize(
        IReadOnlyList<string> tokens,
        IReadOnlyList<string>? concepts,
        IEnumerable<string> labels,
        IEnumerable<string> components)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(components);

        IEnumerable<string> terms;
        if (TextModeUsed == TextMode.Claude)
        {
            terms = concepts?.Distinct(StringComparer.Ordinal)
                ?? throw new InvalidOperationException("The model compares by concepts: the request must carry them (the spaces must not be mixed).");
        }
        else
        {
            terms = concepts is null
                ? tokens
                : throw new InvalidOperationException("The model compares by words: the request must not carry concepts (the spaces must not be mixed).");
        }

        var blocks = new BlockVectors(
            BlockVectorizer.TextBlock(terms, _textVocabulary, _idf),
            BlockVectorizer.SetBlock(labels, _labelVocabulary),
            BlockVectorizer.SetBlock(AreaPrefixes.Of(components), _areaVocabulary));

        var vector = BlockVectorizer.Combine(
            blocks.Text,
            blocks.Labels,
            blocks.Area,
            _textVocabulary.Size,
            _labelVocabulary.Size,
            AlphaText,
            AlphaLabels,
            AlphaArea);

        return (blocks, vector);
    }
}
