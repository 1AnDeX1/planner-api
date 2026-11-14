namespace Planner.Application.Abstractions.Persistence;

public interface ITrackerLinkQueries
{
    /// <summary>Whether the user has a tracker account confirmed on this connection.</summary>
    Task<bool> HasLinkAsync(Guid connectionId, Guid userId, CancellationToken ct);

    /// <summary>The members of the project that have confirmed a tracker account (only the user ids, never the accounts).</summary>
    Task<IReadOnlyList<Guid>> ListLinkedMemberIdsAsync(Guid projectId, CancellationToken ct);
}
