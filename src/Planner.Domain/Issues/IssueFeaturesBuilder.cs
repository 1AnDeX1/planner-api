using Planner.Domain.Common;
using Planner.Domain.Projects;
using Planner.Domain.Text;

namespace Planner.Domain.Issues;

/// <summary>Builds the features of an issue: the "at creation" snapshot and the "final" one (plan 20).</summary>
public static class IssueFeaturesBuilder
{
    public static IssueFeatures Build(
        CreationSnapshot snapshot,
        StoryPointsAtCreation storyPoints,
        ComplexityMapping mapping,
        int mappingVersion,
        DateTimeOffset now)
    {
        Guard.NotNull(snapshot);
        Guard.NotNull(mapping);

        return new IssueFeatures(
            IssueFeatures.CurrentVersion,
            FeatureNormalizer.NormalizeType(snapshot.IssueType) ?? string.Empty,
            Sorted(snapshot.Components),
            Sorted(snapshot.Labels),
            snapshot.Summary,
            snapshot.Description,
            Tokenizer.Tokenize(snapshot.Summary, snapshot.Description),
            storyPoints.Value,
            storyPoints.Origin,
            mapping.Map(storyPoints.Value),
            mappingVersion,
            now);
    }

    /// <summary>
    /// The features of the issue as it is now (variant <c>final</c>, plan 20): the current type, components, labels, summary and description,
    /// with the same tokenizer and feature version as the snapshot at creation. Story points and complexity are not part of it (the forecast
    /// reads neither). Built from the stored fields only, so it can be rebuilt at any time without the tracker.
    /// </summary>
    public static IssueFeatures BuildFinal(
        string issueType,
        IReadOnlyList<string> components,
        IReadOnlyList<string> labels,
        string summary,
        string description,
        DateTimeOffset now)
    {
        Guard.NotNull(components);
        Guard.NotNull(labels);
        Guard.NotNull(summary);
        Guard.NotNull(description);

        return new IssueFeatures(
            IssueFeatures.CurrentVersion,
            FeatureNormalizer.NormalizeType(issueType) ?? string.Empty,
            Sorted(components),
            Sorted(labels),
            summary,
            description,
            Tokenizer.Tokenize(summary, description),
            null,
            StoryPointsOrigin.None,
            null,
            0,
            now);
    }

    // The snapshot stores the values sorted (the arrays in the database are compared and shown in a stable order);
    // the forecast engine builds sets from them and does not depend on the order.
    private static string[] Sorted(IReadOnlyList<string> values)
        => [.. FeatureNormalizer.NormalizeSet(values).Order(StringComparer.Ordinal)];
}
