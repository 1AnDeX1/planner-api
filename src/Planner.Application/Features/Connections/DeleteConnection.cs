using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Connections;

public sealed record DeleteConnectionCommand(Guid ConnectionId) : ICommand<Unit>;

public sealed class DeleteConnectionHandler(
    ICurrentUser currentUser,
    ITrackerConnectionRepository connections) : ICommandHandler<DeleteConnectionCommand, Unit>
{
    public const string InUseCode = "connection.in_use";

    public async Task<Result<Unit>> HandleAsync(DeleteConnectionCommand command, CancellationToken ct)
    {
        var owned = await ConnectionAccess.GetOwnedAsync(currentUser, connections, command.ConnectionId, ct);
        if (owned.IsFailure)
        {
            return owned.Error!;
        }

        if (await connections.HasProjectsAsync(command.ConnectionId, ct))
        {
            return Error.Conflict(InUseCode);
        }

        connections.Remove(owned.Value);
        return Unit.Value;
    }
}
