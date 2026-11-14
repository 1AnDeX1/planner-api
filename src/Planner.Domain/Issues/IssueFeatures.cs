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
        int? complexity,
        int complexityMappingVersion,
        DateTimeOffset builtAt)
    {
        FeatureVersion = featureVersion;
        IssueType = issueType;
        Components = components;
        Labels = labels;
        Summary = summary;
        Description = description;
        Tokens = tokens;
        StoryPoints = storyPoints;
        Complexity = complexity;
        ComplexityMappingVersion = complexityMappingVersion;
        BuiltAt = builtAt.ToUniversalTime();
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

    /// <summary>The story points when work started; null when unknown.</summary>
    public decimal? StoryPoints { get; private set; }

    /// <summary>Complexity 1..10 by the project's mapping; null when unknown.</summary>
    public int? Complexity { get; private set; }

    /// <summary>The version of the complexity mapping <see cref="Complexity"/> was computed with.</summary>
    public int ComplexityMappingVersion { get; private set; }

    public DateTimeOffset BuiltAt { get; private set; }

    /// <summary>The same snapshot with other story points and the complexity that goes with them.</summary>
    public IssueFeatures WithStoryPoints(decimal? storyPoints, ComplexityMapping mapping, int mappingVersion)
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
            storyPoints,
            mapping.Map(storyPoints),
            mappingVersion,
            BuiltAt);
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
            mapping.Map(StoryPoints),
            mappingVersion,
            BuiltAt);
    }
}
