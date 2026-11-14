using Planner.Application.Features.Me;

namespace Planner.Application.Abstractions.Persistence;

public interface IMeQueries
{
    /// <summary>Projects the user belongs to (not archived), by name.</summary>
    Task<IReadOnlyList<MembershipDto>> GetMembershipsAsync(Guid userId, CancellationToken ct);
}
