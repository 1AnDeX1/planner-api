using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>What the forecast form offers in its fields.</summary>
[Route("projects/{projectId:guid}")]
public sealed class ForecastInputOptionsController : ApiControllerBase
{
    /// <summary>
    /// The values for the fields of the forecast form, counted over the usable issues of the project: every issue type with its count and whether the
    /// type has enough issues for a forecast (<c>forecastable</c>: at least <c>nMin</c> of the project), and the most frequent components and labels
    /// (at most 100 each). Most frequent first, then by name. Any member of the project.
    /// </summary>
    [HttpGet("forecast-input-options", Name = "getForecastInputOptions")]
    [ProducesResponseType<ForecastInputOptionsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        Guid projectId,
        [FromServices] IQueryHandler<GetForecastInputOptionsQuery, ForecastInputOptionsDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetForecastInputOptionsQuery(projectId), ct)).ToActionResult(this);
}
