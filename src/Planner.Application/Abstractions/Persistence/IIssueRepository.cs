using Planner.Domain.Issues;

namespace Planner.Application.Abstractions.Persistence;

public interface IIssueRepository
{
    /// <summary>The tracked issue of the project with its snapshot and timeline, or null.</summary>
    Task<Issue?> GetByExternalIdAsync(Guid projectId, string externalId, CancellationToken ct);

    /// <summary>The tracked issue with its snapshot and timeline, or null.</summary>
    Task<Issue?> GetAsync(Guid issueId, CancellationToken ct);

    /// <summary>The tracked issues with these ids and their features, read by one query.</summary>
    Task<IReadOnlyList<Issue>> ListAsync(IReadOnlyCollection<Guid> issueIds, CancellationToken ct);

    /// <summary>
    /// Stops tracking issues whose changes are already saved, so that a long job that goes through thousands of them does not keep (and compare)
    /// all of them. The objects must not be changed afterwards.
    /// </summary>
    void Release(IReadOnlyCollection<Issue> issues);

    void Add(Issue issue);

    /// <summary>
    /// Waits until no other transaction is writing the features of the issues of this project, and holds that right until the current
    /// transaction ends. Taken first by everything that writes <c>issue_features_final</c> (plan 20: the import and the backfill), so that two of them
    /// never insert or overwrite the row of one issue at the same time. Read the issues after taking it.
    /// </summary>
    Task LockFeaturesAsync(Guid projectId, CancellationToken ct);
}
