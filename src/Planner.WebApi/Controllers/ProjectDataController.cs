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
    /// How often the schedule imports the project, when the next scheduled run is due (an estimate) and how the latest imports went.
    /// Team leads only.
    /// </summary>
    [TeamLeadOnly]
    [HttpGet("sync-schedule", Name = "getSyncSchedule")]
    [EndpointDescription("The schedule of the imports of the project: autoSyncMode (off, hourly, every6h, daily), nextRunAt (an estimate: the earliest moment a scheduled run is due, the incremental one not before the end of the pause that follows a failed run; null when nothing is scheduled, the schedule is switched off on the server, or the project is suspended), lastSuccessAt and consecutiveFailures of the imports (full and incremental, whoever started them), and suspensionReason (null, or credentialsRejected: the tracker rejected the credentials in a scheduled run, and nothing is started until an import succeeds or the credentials of the connection are replaced). Team leads only.")]
    [ProducesResponseType<SyncScheduleDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSyncSchedule(
        Guid id,
        [FromServices] IQueryHandler<GetSyncScheduleQuery, SyncScheduleDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetSyncScheduleQuery(id), ct)).ToActionResult(this);

    /// <summary>
    /// Sets how often the schedule imports the project (<c>off</c> switches it off). Team leads only; recorded in the journal of the
    /// project. Nothing is started by this call.
    /// </summary>
    [TeamLeadOnly]
    [HttpPut("sync-schedule", Name = "updateSyncSchedule")]
    [EndpointDescription("Sets the schedule of the imports: off, hourly, every6h or daily. Any mode but off also gives the project a full import once a week (Sunday night, UTC). Failed imports never change the mode: after a failed scheduled run the next incremental one waits min(interval, 15 minutes x 2^consecutiveFailures), the weekly full one does not wait, and rejected credentials suspend both (see getSyncSchedule). Team leads only; a change is recorded in the journal of the project (sync.schedule_changed). Nothing is started by this call.")]
    [ProducesResponseType<SyncScheduleDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateSyncSchedule(
        Guid id,
        [FromBody] UpdateSyncScheduleRequest request,
        [FromServices] ICommandHandler<UpdateSyncScheduleCommand, SyncScheduleDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new UpdateSyncScheduleCommand(id, request.AutoSyncMode), ct)).ToActionResult(this);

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
