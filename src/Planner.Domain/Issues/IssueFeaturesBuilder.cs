using Planner.Domain.Common;
using Planner.Domain.Projects;
using Planner.Domain.Text;

namespace Planner.Domain.Issues;

/// <summary>Builds the "at creation" snapshot of an issue.</summary>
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

    // The snapshot stores the values sorted (the arrays in the database are compared and shown in a stable order);
    // the forecast engine builds sets from them and does not depend on the order.
    private static string[] Sorted(IReadOnlyList<string> values)
        => [.. FeatureNormalizer.NormalizeSet(values).Order(StringComparer.Ordinal)];
}
