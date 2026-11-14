using System.Text.Json;
using Planner.Application.Abstractions.Security;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Members;

/// <summary>A member of a project as a team lead sees them. The address is shown to team leads only (the list is theirs alone).</summary>
public sealed record MemberDto(Guid UserId, string DisplayName, string Email, ProjectRole Role, DateTimeOffset AddedAt)
{
    public static MemberDto From(ProjectMember member, UserInfo user)
        => new(member.UserId, user.DisplayName, user.Email, member.Role, member.AddedAt);
}

public static class MemberErrors
{
    public const string UserNotFoundCode = "member.user_not_found";
    public const string AlreadyExistsCode = "member.already_exists";
    public const string NotFoundCode = "member.not_found";
    public const string LastTeamLeadCode = "member.last_team_lead";
}

internal static class MemberRoles
{
    /// <summary>The API names the roles in camelCase (<c>developer</c>, <c>teamLead</c>); nothing else (not a number, not another case) is accepted.</summary>
    public static bool TryParse(string? text, out ProjectRole role)
    {
        foreach (var candidate in Enum.GetValues<ProjectRole>())
        {
            if (string.Equals(text, Name(candidate), StringComparison.Ordinal))
            {
                role = candidate;
                return true;
            }
        }

        role = default;
        return false;
    }

    /// <summary>The role as it appears in the API and in audit details.</summary>
    public static string Name(ProjectRole role) => JsonNamingPolicy.CamelCase.ConvertName(role.ToString());
}
