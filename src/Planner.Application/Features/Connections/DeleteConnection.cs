using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Connections;

public sealed record DeleteConnectionCommand(Guid ConnectionId) : ICommand<Unit>;

public sealed class DeleteConnectionHandler : ICommandHandler<DeleteConnectionCommand, Unit>
{
    public const string InUseCode = "connection.in_use";

    private readonly ICurrentUser _currentUser;
    private readonly ITrackerConnectionRepository _connections;

    public DeleteConnectionHandler(ICurrentUser currentUser, ITrackerConnectionRepository connections)
    {
        _currentUser = currentUser;
        _connections = connections;
    }

    public async Task<Result<Unit>> HandleAsync(DeleteConnectionCommand command, CancellationToken ct)
    {
        var owned = await ConnectionAccess.GetOwnedAsync(_currentUser, _connections, command.ConnectionId, ct);
        if (owned.IsFailure)
        {
            return owned.Error!;
        }

        if (await _connections.HasProjectsAsync(command.ConnectionId, ct))
        {
            return Error.Conflict(InUseCode);
        }

        _connections.Remove(owned.Value);
        return Unit.Value;
    }
}
