using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Me;

public sealed record MembershipDto(Guid ProjectId, string ProjectName, ProjectRole Role);

/// <summary>Wire format of <c>GET /me</c> (contract C5).</summary>
public sealed record MeDto(Guid Id, string DisplayName, IReadOnlyList<MembershipDto> Memberships);

public sealed record GetMeQuery : IQuery<MeDto>;

public sealed class GetMeHandler : IQueryHandler<GetMeQuery, MeDto>
{
    public const string UnauthorizedCode = "auth.unauthorized";

    private readonly ICurrentUser _currentUser;
    private readonly IIdentityService _identity;
    private readonly IMeQueries _queries;

    public GetMeHandler(ICurrentUser currentUser, IIdentityService identity, IMeQueries queries)
    {
        _currentUser = currentUser;
        _identity = identity;
        _queries = queries;
    }

    public async Task<Result<MeDto>> HandleAsync(GetMeQuery query, CancellationToken ct)
    {
        if (!_currentUser.IsAuthenticated)
        {
            return Error.Unauthorized(UnauthorizedCode);
        }

        var userId = _currentUser.RequireUserId();
        var user = await _identity.FindByIdAsync(userId, ct);
        if (user is not { IsActive: true })
        {
            return Error.Unauthorized(UnauthorizedCode);
        }

        var memberships = await _queries.GetMembershipsAsync(userId, ct);
        return new MeDto(user.Id, user.DisplayName, memberships);
    }
}
