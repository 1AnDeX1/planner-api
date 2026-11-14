using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions;
using Planner.Application.Common;
using Planner.Application.Features.Audit;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>The journal of administrative actions of a project. Team leads only.</summary>
[Route("projects/{projectId:guid}/audit")]
public sealed class AuditController : ApiControllerBase
{
    /// <summary>
    /// The administrative actions of the project, newest first: creation, deletion, status mapping, complexity mapping, calendar, forecast
    /// parameters, members and requested syncs. Entries about forecasts and analogs and about linking tracker accounts are private to the
    /// people who made them and are never returned. <c>action</c> must be one of the returned actions (<c>400 action: invalid</c> otherwise);
    /// <c>from</c> is inclusive and <c>to</c> exclusive (ISO-8601, UTC). <c>actor</c> is null when the user has been deleted.
    /// </summary>
    [TeamLeadOnly]
    [HttpGet(Name = "listAuditEntries")]
    [ProducesResponseType<PagedResult<AuditEntryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromServices] IQueryHandler<ListAuditEntriesQuery, PagedResult<AuditEntryDto>> handler,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? action = null,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null)
        => (await handler.HandleAsync(new ListAuditEntriesQuery(projectId, page, pageSize, action, from, to), ct)).ToActionResult(this);
}
