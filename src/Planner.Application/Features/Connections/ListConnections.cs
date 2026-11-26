using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Connections;

public sealed record ListConnectionsQuery : IQuery<IReadOnlyList<ConnectionDto>>;

public sealed class ListConnectionsHandler
    : IQueryHandler<ListConnectionsQuery, IReadOnlyList<ConnectionDto>>
{
    private readonly ICurrentUser _currentUser;
    private readonly IConnectionQueries _queries;

    public ListConnectionsHandler(ICurrentUser currentUser, IConnectionQueries queries)
    {
        _currentUser = currentUser;
        _queries = queries;
    }

    public async Task<Result<IReadOnlyList<ConnectionDto>>> HandleAsync(ListConnectionsQuery query, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
        {
            return Error.Unauthorized(ConnectionAccess.UnauthorizedCode);
        }

        return Result.Success(await _queries.ListByOwnerAsync(userId, ct));
    }
}
