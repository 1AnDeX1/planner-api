using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;

namespace Planner.Application.Features.Connections;

/// <summary>The outcome of a check. A tracker failure is a result (<c>Ok = false</c>), not a failed request.</summary>
public sealed record ConnectionTestResult(bool Ok, ConnectionStatus Status, DateTimeOffset CheckedAt, string? ErrorCode);

public sealed record TestConnectionCommand(Guid ConnectionId) : ICommand<ConnectionTestResult>;

public sealed class TestConnectionHandler(
    ICurrentUser currentUser,
    ITrackerConnectionRepository connections,
    ITrackerAdapterFactory adapters,
    IConnectionInfoFactory infos,
    TimeProvider timeProvider) : ICommandHandler<TestConnectionCommand, ConnectionTestResult>
{
    public async Task<Result<ConnectionTestResult>> HandleAsync(TestConnectionCommand command, CancellationToken ct)
    {
        var owned = await ConnectionAccess.GetOwnedAsync(currentUser, connections, command.ConnectionId, ct);
        if (owned.IsFailure)
        {
            return owned.Error!;
        }

        var connection = owned.Value;
        var now = timeProvider.GetUtcNow();

        var adapter = adapters.Get(connection.Type);
        if (adapter is null)
        {
            // Nothing was checked, so nothing is recorded.
            return new ConnectionTestResult(false, connection.Status, now, TrackerErrors.UnavailableCode);
        }

        var info = infos.Create(connection);
        if (info.IsFailure)
        {
            // Nothing was checked, so nothing is recorded; the code tells the user to send the credentials again.
            return new ConnectionTestResult(false, connection.Status, now, info.Error!.Code);
        }

        var check = await adapter.TestConnectionAsync(info.Value, ct);
        connection.MarkChecked(now);

        if (check.IsSuccess)
        {
            connection.MarkActive(now);
            return new ConnectionTestResult(true, connection.Status, now, null);
        }

        // Rejected credentials make the connection invalid; a temporary failure of the tracker does not.
        if (TrackerErrors.IsCredentialProblem(check.Error!))
        {
            connection.MarkInvalid(now);
        }

        return new ConnectionTestResult(false, connection.Status, now, check.Error!.Code);
    }
}
