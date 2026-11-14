using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Me;

public sealed record MembershipDto(Guid ProjectId, string ProjectName, ProjectRole Role);

/// <summary>Wire format of <c>GET /me</c> (contract C5).</summary>
public sealed record MeDto(Guid Id, string DisplayName, IReadOnlyList<MembershipDto> Memberships);

public sealed record GetMeQuery : IQuery<MeDto>;

public sealed class GetMeHandler(
    ICurrentUser currentUser,
    IIdentityService identity,
    IMeQueries queries) : IQueryHandler<GetMeQuery, MeDto>
{
    public const string UnauthorizedCode = "auth.unauthorized";

    public async Task<Result<MeDto>> HandleAsync(GetMeQuery query, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated)
        {
            return Error.Unauthorized(UnauthorizedCode);
        }

        var userId = currentUser.RequireUserId();
        var user = await identity.FindByIdAsync(userId, ct);
        if (user is not { IsActive: true })
        {
            return Error.Unauthorized(UnauthorizedCode);
        }

        var memberships = await queries.GetMembershipsAsync(userId, ct);
        return new MeDto(user.Id, user.DisplayName, memberships);
    }
}
