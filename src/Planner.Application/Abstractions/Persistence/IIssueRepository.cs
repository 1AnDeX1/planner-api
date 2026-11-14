using Planner.Domain.Issues;

namespace Planner.Application.Abstractions.Persistence;

public interface IIssueRepository
{
    /// <summary>The tracked issue of the project with its snapshot and timeline, or null.</summary>
    Task<Issue?> GetByExternalIdAsync(Guid projectId, string externalId, CancellationToken ct);

    /// <summary>The tracked issue with its snapshot and timeline, or null.</summary>
    Task<Issue?> GetAsync(Guid issueId, CancellationToken ct);

    void Add(Issue issue);
}
