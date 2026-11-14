using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Integrations;

namespace Planner.Application.Features.Connections;

/// <summary>A connection is seen and changed by its owner only; a foreign or a missing one is "not found" either way.</summary>
internal static class ConnectionAccess
{
    public const string NotFoundCode = "connection.not_found";
    public const string UnauthorizedCode = "auth.unauthorized";

    public static async Task<Result<TrackerConnection>> GetOwnedAsync(
        ICurrentUser currentUser,
        ITrackerConnectionRepository connections,
        Guid connectionId,
        CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Unauthorized(UnauthorizedCode);
        }

        var connection = await connections.GetAsync(connectionId, ct);
        return connection is null || connection.OwnerUserId != userId
            ? Error.NotFound(NotFoundCode)
            : connection;
    }
}
