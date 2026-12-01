namespace Planner.Application.Abstractions.Forecasting;

/// <summary>A usable issue of the project whose concepts are still to be extracted.</summary>
public sealed record ConceptCandidate(Guid IssueId, string Summary, string? Description);

/// <summary>How many usable issues of a project have concepts of the current version.</summary>
public sealed record ConceptIndexCounts(int Extracted, int Eligible);

/// <summary>
/// The concepts of the issues, kept with the snapshot of their features (<c>issue_features.concepts</c>) and, as a set of their own, with the
/// final features (<c>issue_features_final.concepts</c>, plan 20). Writing is by a direct update of
/// those columns: the aggregate of the issue is not loaded, and the import and the extraction never overwrite one another's columns.
/// </summary>
public interface IConceptIndexStore
{
    Task<ConceptIndexCounts> CountAsync(Guid projectId, string version, CancellationToken ct);

    /// <summary>Up to <paramref name="take"/> usable issues without concepts of <paramref name="version"/>, in a fixed order (the oldest completed first).</summary>
    Task<IReadOnlyList<ConceptCandidate>> ListMissingAsync(Guid projectId, string version, int take, CancellationToken ct);

    /// <summary>Stores the concepts (a task with none is stored as empty, so that it is not asked again until the version changes).</summary>
    Task SaveAsync(IReadOnlyDictionary<Guid, IReadOnlyList<string>> concepts, string version, DateTimeOffset now, CancellationToken ct);

    /// <summary>
    /// The final features (plan 20, <c>issue_features_final</c>) that have no concepts of <paramref name="version"/> yet: gives them the concepts
    /// of the snapshot at creation of the same issue when the summary and the description of both are the same (ordinal) and the snapshot has
    /// concepts of that version. No request to the service. Returns how many were copied.
    /// </summary>
    Task<int> CopyFinalFromCreationAsync(Guid projectId, string version, DateTimeOffset now, CancellationToken ct);

    /// <summary>
    /// Up to <paramref name="take"/> usable issues whose <b>final</b> features have no concepts of <paramref name="version"/> and whose final
    /// text differs from the text at creation (only those need a request: the others are copied), the oldest completed first.
    /// </summary>
    Task<IReadOnlyList<ConceptCandidate>> ListMissingFinalAsync(Guid projectId, string version, int take, CancellationToken ct);

    /// <summary>Stores the concepts of the final features, as <see cref="SaveAsync"/> does for the snapshot at creation.</summary>
    Task SaveFinalAsync(IReadOnlyDictionary<Guid, IReadOnlyList<string>> concepts, string version, DateTimeOffset now, CancellationToken ct);
}
