using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Contracts;

namespace Planner.WebApi.Controllers;

[Route("system")]
public sealed class SystemController(TimeProvider timeProvider) : ApiControllerBase
{
    /// <summary>Liveness probe of the whole request pipeline. Anonymous; exists permanently.</summary>
    [AllowAnonymous]
    [HttpGet("ping", Name = "getSystemPing")]
    [ProducesResponseType<PingResponse>(StatusCodes.Status200OK)]
    public ActionResult<PingResponse> Ping()
        => new PingResponse("ok", timeProvider.GetUtcNow());
}
