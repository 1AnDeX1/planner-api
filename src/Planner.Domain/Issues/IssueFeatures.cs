using Planner.Domain.Common;
using Planner.Domain.Projects;
using Planner.Domain.Text;

namespace Planner.Domain.Issues;

/// <summary>
/// The snapshot of an issue "at creation" that similarity is computed from (docs/DATABASE.md, 4.7). Immutable: a changed
/// snapshot is a new instance (<see cref="Issue.ReplaceFeatures"/>). Only this snapshot, never the current fields of the issue,
/// is used to search for analogs, so that nothing the issue became later leaks into its description.
/// </summary>
public sealed class IssueFeatures
{
    /// <summary>The version of the algorithm that builds the snapshot (includes the tokenizer version).</summary>
    public const int CurrentVersion = Tokenizer.Version;

    /// <summary>For ORM materialization only.</summary>
    private IssueFeatures()
    {
    }

    internal IssueFeatures(
        int featureVersion,
        string issueType,
        IReadOnlyList<string> components,
        IReadOnlyList<string> labels,
        string summary,
        string description,
        IReadOnlyList<string> tokens,
        decimal? storyPoints,
        StoryPointsOrigin storyPointsOrigin,
        int? complexity,
        int complexityMappingVersion,
        DateTimeOffset builtAt,
        IReadOnlyList<string>? concepts = null,
        string? conceptsVersion = null,
        DateTimeOffset? conceptsBuiltAt = null)
    {
        FeatureVersion = featureVersion;
        IssueType = issueType;
        Components = components;
        Labels = labels;
        Summary = summary;
        Description = description;
        Tokens = tokens;
        StoryPoints = storyPoints;
        StoryPointsOrigin = storyPointsOrigin;
        Complexity = complexity;
        ComplexityMappingVersion = complexityMappingVersion;
        BuiltAt = builtAt.ToUniversalTime();
        Concepts = concepts;
        ConceptsVersion = conceptsVersion;
        ConceptsBuiltAt = conceptsBuiltAt?.ToUniversalTime();
    }

    public int FeatureVersion { get; private set; }

    /// <summary>Trimmed and lower-cased.</summary>
    public string IssueType { get; private set; } = string.Empty;

    /// <summary>Trimmed, lower-cased, without empty values and duplicates, in ordinal order.</summary>
    public IReadOnlyList<string> Components { get; private set; } = [];

    /// <summary>Trimmed, lower-cased, without empty values and duplicates, in ordinal order.</summary>
    public IReadOnlyList<string> Labels { get; private set; } = [];

    public string Summary { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    /// <summary>Output of <see cref="Tokenizer"/> for the summary and the description; repeats are kept.</summary>
    public IReadOnlyList<string> Tokens { get; private set; } = [];

    /// <summary>The story points of the snapshot: the value at creation, else the first one set afterwards; null when unknown.</summary>
    public decimal? StoryPoints { get; private set; }

    /// <summary>Where <see cref="StoryPoints"/> come from; chronological checks use the complexity only when this is <see cref="StoryPointsOrigin.Creation"/>.</summary>
    public StoryPointsOrigin StoryPointsOrigin { get; private set; }

    /// <summary>Complexity 1..10 by the project's mapping; null when unknown.</summary>
    public int? Complexity { get; private set; }

    /// <summary>The version of the complexity mapping <see cref="Complexity"/> was computed with.</summary>
    public int ComplexityMappingVersion { get; private set; }

    public DateTimeOffset BuiltAt { get; private set; }

    /// <summary>
    /// The normalized concepts of the text (up to eight), extracted by a language model for the comparison mode <c>claude</c>; null until they
    /// are extracted. An empty list means the model found none (so it is not asked again). They belong to the text: a snapshot with another
    /// summary or description does not inherit them (see <see cref="CarryConceptsFrom"/>).
    /// </summary>
    public IReadOnlyList<string>? Concepts { get; private set; }

    /// <summary>The version of the prompt and of the normalization <see cref="Concepts"/> come from.</summary>
    public string? ConceptsVersion { get; private set; }

    public DateTimeOffset? ConceptsBuiltAt { get; private set; }

    /// <summary>The same snapshot with the concepts of an earlier one of the same text, so that rebuilding a snapshot does not lose them.</summary>
    internal IssueFeatures CarryConceptsFrom(IssueFeatures? previous)
    {
        if (previous?.ConceptsVersion is null
            || !string.Equals(previous.Summary, Summary, StringComparison.Ordinal)
            || !string.Equals(previous.Description, Description, StringComparison.Ordinal))
        {
            return this;
        }

        return new IssueFeatures(
            FeatureVersion, IssueType, Components, Labels, Summary, Description, Tokens, StoryPoints, StoryPointsOrigin, Complexity,
            ComplexityMappingVersion, BuiltAt, previous.Concepts, previous.ConceptsVersion, previous.ConceptsBuiltAt);
    }

    /// <summary>The same snapshot with the complexity recomputed from the stored story points.</summary>
    public IssueFeatures WithComplexity(ComplexityMapping mapping, int mappingVersion)
    {
        Guard.NotNull(mapping);

        return new IssueFeatures(
            FeatureVersion,
            IssueType,
            Components,
            Labels,
            Summary,
            Description,
            Tokens,
            StoryPoints,
            StoryPointsOrigin,
            mapping.Map(StoryPoints),
            mappingVersion,
            BuiltAt,
            Concepts,
            ConceptsVersion,
            ConceptsBuiltAt);
    }
}
