using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Connections;

public sealed record ListConnectionsQuery : IQuery<IReadOnlyList<ConnectionDto>>;

public sealed class ListConnectionsHandler(ICurrentUser currentUser, IConnectionQueries queries)
    : IQueryHandler<ListConnectionsQuery, IReadOnlyList<ConnectionDto>>
{
    public async Task<Result<IReadOnlyList<ConnectionDto>>> HandleAsync(ListConnectionsQuery query, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Unauthorized(ConnectionAccess.UnauthorizedCode);
        }

        return Result.Success(await queries.ListByOwnerAsync(userId, ct));
    }
}
