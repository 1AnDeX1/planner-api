using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions;
using Planner.WebApi.Extensions.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Application.Common;
using Planner.Application.Features.Members;
using Planner.WebApi.Contracts.Projects;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>Who has access to a project and in which role. Team leads only: the list shows email addresses.</summary>
[Route("projects/{projectId:guid}/members")]
public sealed class MembersController : ApiControllerBase
{
    /// <summary>The members of the project, team leads first, then by name.</summary>
    [TeamLeadOnly]
    [HttpGet(Name = "listMembers")]
    [ProducesResponseType<IReadOnlyList<MemberDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromServices] IQueryHandler<ListMembersQuery, IReadOnlyList<MemberDto>> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new ListMembersQuery(projectId), ct)).ToActionResult(this);

    /// <summary>
    /// Gives a registered user access to the project by their email address (no invitation is sent: the user must already have an account).
    /// <c>404 member.user_not_found</c> when the address is not registered or the account is disabled, <c>409 member.already_exists</c> when
    /// the user is already a member.
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Admin)]
    [TeamLeadOnly]
    [HttpPost(Name = "addMember")]
    [ProducesResponseType<MemberDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Add(
        Guid projectId,
        [FromBody] AddMemberRequest request,
        [FromServices] ICommandHandler<AddMemberCommand, MemberDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new AddMemberCommand(projectId, request.Email, request.Role), ct)).ToCreatedResult(this);

    /// <summary>Changes the role of a member. The last team lead cannot be lowered (<c>409 member.last_team_lead</c>).</summary>
    [TeamLeadOnly]
    [HttpPut("{userId:guid}", Name = "changeMemberRole")]
    [ProducesResponseType<MemberDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeRole(
        Guid projectId,
        Guid userId,
        [FromBody] ChangeMemberRoleRequest request,
        [FromServices] ICommandHandler<ChangeMemberRoleCommand, MemberDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new ChangeMemberRoleCommand(projectId, userId, request.Role), ct)).ToActionResult(this);

    /// <summary>
    /// Takes the member's access away. The last team lead cannot be removed (<c>409 member.last_team_lead</c>); a team lead may remove
    /// themselves when another one stays. The member's forecasts are kept and readable again if the user is added back.
    /// </summary>
    [TeamLeadOnly]
    [HttpDelete("{userId:guid}", Name = "removeMember")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Remove(
        Guid projectId,
        Guid userId,
        [FromServices] ICommandHandler<RemoveMemberCommand, Unit> handler,
        CancellationToken ct)
    {
        // Typed as the non-generic Result so that success is 204 No Content, not 200 with an empty body.
        Result result = await handler.HandleAsync(new RemoveMemberCommand(projectId, userId), ct);
        return result.ToActionResult(this);
    }
}
