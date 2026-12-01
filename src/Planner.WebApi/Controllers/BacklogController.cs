using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Application.Common;
using Planner.Application.Features.Backlog;
using Planner.WebApi.Contracts.Backlog;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.Extensions.RateLimiting;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>
/// The open issues of the project's tracker and the forecasts made from them. Every member of the project may use it; a forecast made here
/// belongs to its author like any other.
/// </summary>
[Route("projects/{projectId:guid}")]
public sealed class BacklogController : ApiControllerBase
{
    /// <summary>The open issues of the project, read from its tracker now.</summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [HttpGet("backlog", Name = "getBacklog")]
    [EndpointDescription("The open (not done) issues of the project in the order of the backlog, read from the tracker on demand and not stored. scope: backlog (default) or activeSprint; text: words to look for in the titles (never a query of the tracker); limit 1-100 (50 by default); offset 0-1000. The tracker gives no total: hasMore says whether there are further issues. An answer of Jira may be up to 60 seconds old. 400 backlog.sprint_scope_unsupported: the project has no sprints. 400 tracker.unsupported: the tracker cannot list open issues. Failures of the tracker are the tracker.* codes.")]
    [ProducesResponseType<BacklogDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        Guid projectId,
        [FromServices] IQueryHandler<GetBacklogQuery, BacklogDto> handler,
        CancellationToken ct,
        [FromQuery] string? scope = null,
        [FromQuery] string? text = null,
        [FromQuery] int? limit = null,
        [FromQuery] int? offset = null)
        => (await handler.HandleAsync(new GetBacklogQuery(projectId, scope, text, limit, offset), ct)).ToActionResult(this);

    /// <summary>Makes a forecast of one open issue and links it to the issue.</summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [RequestBodyLimit(16)]
    [HttpPost("forecasts/from-backlog", Name = "createForecastFromBacklog")]
    [EndpointDescription("Reads the issue from the tracker by its key, makes your forecast of it as createForecast does (title, description, type, components and labels as the issue has them now; the original estimate of the tracker becomes userEstimateMinutes) and links it (linkedSource: backlog). A refusal (status abstained) is saved and not linked. If you already have a forecast linked to the key that has no actual time yet, it is returned with 200 and reused: true, and nothing new is made. 404 issue.not_found_in_tracker; 409 forecast.already_resolved: the issue is done, or your forecast of it has its actual time; 400 tracker.unsupported.")]
    [ProducesResponseType<BacklogForecastDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<BacklogForecastDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateForecast(
        Guid projectId,
        [FromBody] BacklogForecastRequest request,
        [FromServices] ICommandHandler<CreateForecastFromBacklogCommand, BacklogForecastDto> handler,
        CancellationToken ct)
    {
        var result = await handler.HandleAsync(
            new CreateForecastFromBacklogCommand(projectId, request.ExternalKey, request.ConfidentInTask ?? false), ct);

        return result is { IsSuccess: true, Value.Reused: false }
            ? CreatedAtRoute("getForecast", new { projectId, forecastId = result.Value.Forecast.Id }, result.Value)
            : result.ToActionResult(this);
    }

    /// <summary>Makes forecasts of several open issues; one failure does not undo the others.</summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [RequestBodyLimit(16)]
    [HttpPost("forecasts/from-backlog/batch", Name = "createForecastsFromBacklog")]
    [EndpointDescription("createForecastFromBacklog for up to 30 keys, one after another, with one confidentInTask for all. The answer is 200 with one item per key in the order sent: forecastId, forecastStatus, reused and linked, or error { code, errors }. What succeeded stays. After tracker.credentials_rejected, tracker.rate_limited or tracker.unavailable the tracker is not asked again in this request: the remaining keys that would need it get the same code. Errors of the whole request (access, tracker.unsupported, the list itself: externalKeys required or too_many) are ordinary problem responses.")]
    [ProducesResponseType<BacklogBatchDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CreateForecasts(
        Guid projectId,
        [FromBody] BacklogBatchRequest request,
        [FromServices] ICommandHandler<CreateForecastsFromBacklogCommand, BacklogBatchDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(
            new CreateForecastsFromBacklogCommand(projectId, request.ExternalKeys, request.ConfidentInTask ?? false), ct)).ToActionResult(this);
}
