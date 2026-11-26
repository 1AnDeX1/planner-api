namespace Planner.Application.Abstractions.Forecasting;

/// <summary>A usable issue of the project whose concepts are still to be extracted.</summary>
public sealed record ConceptCandidate(Guid IssueId, string Summary, string? Description);

/// <summary>How many usable issues of a project have concepts of the current version.</summary>
public sealed record ConceptIndexCounts(int Extracted, int Eligible);

/// <summary>
/// The concepts of the issues, kept with the snapshot of their features (<c>issue_features.concepts</c>). Writing is by a direct update of
/// those columns: the aggregate of the issue is not loaded, and the import and the extraction never overwrite one another's columns.
/// </summary>
public interface IConceptIndexStore
{
    Task<ConceptIndexCounts> CountAsync(Guid projectId, string version, CancellationToken ct);

    /// <summary>Up to <paramref name="take"/> usable issues without concepts of <paramref name="version"/>, in a fixed order (the oldest completed first).</summary>
    Task<IReadOnlyList<ConceptCandidate>> ListMissingAsync(Guid projectId, string version, int take, CancellationToken ct);

    /// <summary>Stores the concepts (a task with none is stored as empty, so that it is not asked again until the version changes).</summary>
    Task SaveAsync(IReadOnlyDictionary<Guid, IReadOnlyList<string>> concepts, string version, DateTimeOffset now, CancellationToken ct);
}
