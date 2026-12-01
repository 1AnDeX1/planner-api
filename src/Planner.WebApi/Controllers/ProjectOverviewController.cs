using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Planner.Application.Common;
using Planner.Application.Features.Overview;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>The first page of a project.</summary>
[Route("projects/{projectId:guid}/overview")]
public sealed class ProjectOverviewController : ApiControllerBase
{
    /// <summary>The state of the project's data and synchronization with your own forecasts and sprint plans. Any member.</summary>
    [HttpGet(Name = "getProjectOverview")]
    [EndpointDescription("The first page of a project: data (readiness, and sufficient: at least one issue type has nMin usable issues), sync (as getSyncSchedule), forecasts (your own: total, withFact, withinRange, waitingForFact, and the latest five), sprintPlans (your own: how many and the latest changed) and, for a team lead only, coverage (usable issues by type; null for a developer). Nothing of another user is in it. A new project answers with zeros and nulls, not with an error. Any member.")]
    [ProducesResponseType<ProjectOverviewDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        Guid projectId,
        [FromServices] IQueryHandler<GetProjectOverviewQuery, ProjectOverviewDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetProjectOverviewQuery(projectId), ct)).ToActionResult(this);
}
