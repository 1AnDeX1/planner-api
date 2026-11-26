using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;

namespace Planner.Application.Features.Connections;

public sealed record ListConnectionsQuery : IQuery<IReadOnlyList<ConnectionDto>>;

public sealed class ListConnectionsHandler
    : IQueryHandler<ListConnectionsQuery, IReadOnlyList<ConnectionDto>>
{
    private readonly ICurrentUser _currentUser;
    private readonly IConnectionQueries _queries;

    private readonly ITrackerAdapterFactory _adapters;

    public ListConnectionsHandler(ICurrentUser currentUser, IConnectionQueries queries, ITrackerAdapterFactory adapters)
    {
        _currentUser = currentUser;
        _queries = queries;
        _adapters = adapters;
    }

    public async Task<Result<IReadOnlyList<ConnectionDto>>> HandleAsync(ListConnectionsQuery query, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
        {
            return Error.Unauthorized(ConnectionAccess.UnauthorizedCode);
        }

        var connections = await _queries.ListByOwnerAsync(userId, ct);

        // What a tracker can do is known to its adapter, not to the database.
        return Result.Success<IReadOnlyList<ConnectionDto>>(
        [
            .. connections.Select(connection => connection with
            {
                CanCreateIssues = _adapters.Get(connection.TrackerType)?.Capabilities.CanCreateIssues == true,
            }),
        ]);
    }
}
