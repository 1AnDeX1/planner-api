using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions;
using Planner.WebApi.Extensions.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Application.Common;
using Planner.Application.Features.Issues;
using Planner.Application.Features.Sync;
using Planner.WebApi.Contracts.Sync;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>The history of a project: importing it, how it went, and what is in it.</summary>
[Route("projects/{id:guid}")]
public sealed class ProjectDataController : ApiControllerBase
{
    /// <summary>
    /// Starts an import (<c>full</c> or <c>incremental</c>) or a recomputation of the stored issues. Team leads only. The work happens in the
    /// background: the answer is <c>202</c> with the id of the run, whose progress <c>GET /projects/{id}/sync-runs</c> shows.
    /// A project has one active run at a time (<c>409 sync.already_running</c>).
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Sync)]
    [TeamLeadOnly]
    [HttpPost("sync", Name = "startSync")]
    [ProducesResponseType<StartSyncResult>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> StartSync(
        Guid id,
        [FromBody] StartSyncRequest request,
        [FromServices] ICommandHandler<StartSyncCommand, StartSyncResult> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new StartSyncCommand(id, request.Kind), ct)).ToAcceptedResult(this);

    /// <summary>The runs of the project, newest first. Team leads only.</summary>
    [TeamLeadOnly]
    [HttpGet("sync-runs", Name = "listSyncRuns")]
    [ProducesResponseType<PagedResult<SyncRunDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListSyncRuns(
        Guid id,
        [FromServices] IQueryHandler<ListSyncRunsQuery, PagedResult<SyncRunDto>> handler,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
        => (await handler.HandleAsync(new ListSyncRunsQuery(id, page, pageSize), ct)).ToActionResult(this);

    /// <summary>
    /// How much of the history can be used as analogs and why the rest cannot, how reliable it is, which statuses still wait for
    /// a confirmed role, and whether anything is out of date. Team leads only.
    /// </summary>
    [TeamLeadOnly]
    [HttpGet("data-quality", Name = "getDataQuality")]
    [ProducesResponseType<DataQualityDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDataQuality(
        Guid id,
        [FromServices] IQueryHandler<GetDataQualityQuery, DataQualityDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetDataQualityQuery(id), ct)).ToActionResult(this);

    /// <summary>The issue types, components and labels of the usable history, with counts: the choices of the forecast form. Any member.</summary>
    [HttpGet("facets", Name = "getFacets")]
    [ProducesResponseType<FacetsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFacets(
        Guid id,
        [FromServices] IQueryHandler<GetFacetsQuery, FacetsDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetFacetsQuery(id), ct)).ToActionResult(this);
}
