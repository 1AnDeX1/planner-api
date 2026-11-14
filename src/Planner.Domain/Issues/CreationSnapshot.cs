namespace Planner.Domain.Issues;

/// <summary>What the issue looked like when it was created; the input of <see cref="IssueFeaturesBuilder"/>.</summary>
public sealed record CreationSnapshot(
    string IssueType,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    string Summary,
    string Description);
