using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Planner.Application.Common;
using Planner.Application.Features.Meta;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

[AllowAnonymous]
[Route("meta")]
public sealed class MetaController : ApiControllerBase
{
    /// <summary>What this deployment offers: version, forecast engine, whether registration is open, parameter defaults, trackers.</summary>
    [HttpGet(Name = "getMeta")]
    [ProducesResponseType<MetaDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMeta([FromServices] IQueryHandler<GetMetaQuery, MetaDto> handler, CancellationToken ct)
        => (await handler.HandleAsync(new GetMetaQuery(), ct)).ToActionResult(this);
}
