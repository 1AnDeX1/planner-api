using Planner.Domain.Integrations;

namespace Planner.Application.Abstractions.Persistence;

public interface ITrackerPersonRepository
{
    /// <summary>
    /// The people of the connection for the given tracker account ids; the ones that do not exist yet are created
    /// (flagged as bots when listed in <paramref name="botExternalIds"/>). Safe against another import creating the same person at the same time.
    /// </summary>
    Task<IReadOnlyDictionary<string, TrackerPerson>> GetOrCreateAsync(
        Guid connectionId,
        IReadOnlyCollection<string> externalIds,
        IReadOnlyCollection<string> botExternalIds,
        DateTimeOffset now,
        CancellationToken ct);

    /// <summary>The tracked person of the connection that the user has confirmed as their account, or null.</summary>
    Task<TrackerPerson?> GetLinkedAsync(Guid connectionId, Guid userId, CancellationToken ct);

    /// <summary>The ids of the people of the connection that are bots.</summary>
    Task<IReadOnlySet<Guid>> ListBotIdsAsync(Guid connectionId, CancellationToken ct);
}
