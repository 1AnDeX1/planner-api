using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Members;

public sealed record ListMembersQuery(Guid ProjectId) : IQuery<IReadOnlyList<MemberDto>>;

/// <summary>The members of a project, team leads first, then by name. For team leads only. Names and addresses come from one query.</summary>
public sealed class ListMembersHandler : IQueryHandler<ListMembersQuery, IReadOnlyList<MemberDto>>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IIdentityService _identity;

    public ListMembersHandler(IProjectAccess access, IProjectQueries projects, IIdentityService identity)
    {
        _access = access;
        _projects = projects;
        _identity = identity;
    }

    public async Task<Result<IReadOnlyList<MemberDto>>> HandleAsync(ListMembersQuery query, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        // Access was checked, so the project exists; only the members are read (not the aggregate with its statuses).
        var members = await _projects.ListMembersAsync(query.ProjectId, ct);
        var users = (await _identity.ListByIdsAsync([.. members.Select(member => member.UserId)], ct))
            .ToDictionary(user => user.Id);

        IReadOnlyList<MemberDto> items =
        [
            .. members
                .Where(member => users.ContainsKey(member.UserId))
                .Select(member => MemberDto.From(member, users[member.UserId]))
                .OrderBy(member => member.Role == ProjectRole.TeamLead ? 0 : 1)
                .ThenBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(member => member.DisplayName, StringComparer.Ordinal)
                .ThenBy(member => member.UserId),
        ];

        return Result.Success(items);
    }
}
