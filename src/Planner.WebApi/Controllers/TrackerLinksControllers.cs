using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions;
using Planner.WebApi.Extensions.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Application.Common;
using Planner.Application.Features.TrackerLinks;
using Planner.WebApi.Contracts.TrackerLinks;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>
/// Which person of the tracker you are. You pick the account yourself, and it is the only thing that lets Planner show you your own
/// profile of accuracy. After that nobody is shown the account: the answers say only whether it is linked.
/// </summary>
[Route("me/tracker-links/{projectId:guid}")]
public sealed class MeTrackerLinksController : ApiControllerBase
{
    /// <summary>
    /// Looks for people of the project's tracker whose name or account id contains <c>q</c> (2 to 100 characters), to pick yourself from.
    /// At most 20; bots are left out. The names are shown to you and are neither stored nor logged.
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [HttpGet("candidates", Name = "searchTrackerPersons")]
    [ProducesResponseType<IReadOnlyList<TrackerPersonCandidateDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(
        Guid projectId,
        [FromServices] IQueryHandler<SearchTrackerPersonsQuery, IReadOnlyList<TrackerPersonCandidateDto>> handler,
        CancellationToken ct,
        [FromQuery] string? q = null)
        => (await handler.HandleAsync(new SearchTrackerPersonsQuery(projectId, q), ct)).ToActionResult(this);

    /// <summary>Whether you have confirmed a tracker account for this project's tracker connection. Never the account itself.</summary>
    [HttpGet(Name = "getTrackerLink")]
    [ProducesResponseType<TrackerLinkDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        Guid projectId,
        [FromServices] IQueryHandler<GetTrackerLinkQuery, TrackerLinkDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetTrackerLinkQuery(projectId), ct)).ToActionResult(this);

    /// <summary>
    /// Confirms that the tracker account is you. The first user to claim an account keeps it (<c>409 tracker_link.account_taken</c>); a bot cannot
    /// be claimed; an account you had before on the same connection is let go. Nothing proves that you are that person, so a team lead can
    /// revoke a link.
    /// </summary>
    [HttpPut(Name = "putTrackerLink")]
    [ProducesResponseType<TrackerLinkDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Put(
        Guid projectId,
        [FromBody] PutTrackerLinkRequest request,
        [FromServices] ICommandHandler<PutTrackerLinkCommand, TrackerLinkDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new PutTrackerLinkCommand(projectId, request.ExternalAccountId), ct)).ToActionResult(this);

    /// <summary>Lets your tracker account go. Having none is not an error.</summary>
    [HttpDelete(Name = "deleteTrackerLink")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(
        Guid projectId,
        [FromServices] ICommandHandler<DeleteTrackerLinkCommand, Unit> handler,
        CancellationToken ct)
    {
        // Typed as the non-generic Result so that success is 204 No Content.
        Result result = await handler.HandleAsync(new DeleteTrackerLinkCommand(projectId), ct);
        return result.ToActionResult(this);
    }
}

/// <summary>For team leads: who has confirmed a tracker account, and taking such a confirmation back.</summary>
[Route("projects/{projectId:guid}/tracker-links")]
public sealed class ProjectTrackerLinksController : ApiControllerBase
{
    /// <summary>The members who have confirmed a tracker account (team leads only). Says who, never which account.</summary>
    [TeamLeadOnly]
    [HttpGet(Name = "listProjectTrackerLinks")]
    [ProducesResponseType<IReadOnlyList<TrackerLinkMemberDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromServices] IQueryHandler<ListProjectTrackerLinksQuery, IReadOnlyList<TrackerLinkMemberDto>> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new ListProjectTrackerLinksQuery(projectId), ct)).ToActionResult(this);

    /// <summary>Takes a member's confirmed account away (team leads only), so that the member, or somebody else, can claim it again. A member without one is not an error.</summary>
    [TeamLeadOnly]
    [HttpDelete("{userId:guid}", Name = "revokeTrackerLink")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Revoke(
        Guid projectId,
        Guid userId,
        [FromServices] ICommandHandler<RevokeTrackerLinkCommand, Unit> handler,
        CancellationToken ct)
    {
        Result result = await handler.HandleAsync(new RevokeTrackerLinkCommand(projectId, userId), ct);
        return result.ToActionResult(this);
    }
}
