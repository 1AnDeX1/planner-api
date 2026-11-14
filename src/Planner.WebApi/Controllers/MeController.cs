using Microsoft.AspNetCore.Mvc;
using Planner.Application.Common;
using Planner.Application.Features.Me;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

[Route("me")]
public sealed class MeController : ApiControllerBase
{
    /// <summary>The signed-in user and the projects they belong to, with their role in each.</summary>
    [HttpGet(Name = "getMe")]
    [ProducesResponseType<MeDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMe([FromServices] IQueryHandler<GetMeQuery, MeDto> handler, CancellationToken ct)
        => (await handler.HandleAsync(new GetMeQuery(), ct)).ToActionResult(this);
}
