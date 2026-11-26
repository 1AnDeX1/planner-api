using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.Extensions.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.WebApi.Contracts.Forecasts;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>
/// Forecasts of the active time of a new issue. A forecast belongs to its author: nobody else can read or change it, a team lead
/// included (the answer is then <c>404 forecast.not_found</c>).
/// </summary>
[Route("projects/{projectId:guid}/forecasts")]
public sealed class ForecastsController : ApiControllerBase
{
    /// <summary>
    /// Makes a forecast for a new issue: the range P15-P50-P85 of minutes, a confidence level, the risk of exceeding your estimate
    /// and the analogs with the reasons they are similar. When the history is too thin or too scattered the answer is still successful:
    /// <c>status</c> is <c>abstained</c> and <c>abstain</c> says why.
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [RequestBodyLimit(256)]
    [HttpPost(Name = "createForecast")]
    [EndpointDescription("Makes a forecast for a new issue: P15-P50-P85 of minutes, confidence, the risk of exceeding userEstimateMinutes and the analogs: the completed issues of the same type in the cluster of similar tasks the new one belongs to. issueType is required. When the history is too thin, too far or too scattered the answer is still successful: status is abstained and abstain says why (noHistory, tooFewIssues, noSimilar, spreadTooLarge). A forecast is private to its author.")]
    [ProducesResponseType<ForecastDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        Guid projectId,
        [FromBody] CreateForecastRequest request,
        [FromServices] ICommandHandler<CreateForecastCommand, ForecastDto> handler,
        CancellationToken ct)
    {
        var result = await handler.HandleAsync(
            new CreateForecastCommand(
                projectId,
                request.Title,
                request.Description,
                request.IssueType,
                request.Components,
                request.Labels,
                request.UserEstimateMinutes),
            ct);

        return result.ToCreatedAtRouteResult(this, "getForecast", forecast => new { projectId, forecastId = forecast.Id });
    }

    /// <summary>Your own forecasts in the project, newest first.</summary>
    [HttpGet(Name = "listForecasts")]
    [ProducesResponseType<PagedResult<ForecastListItemDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromServices] IQueryHandler<ListForecastsQuery, PagedResult<ForecastListItemDto>> handler,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
        => (await handler.HandleAsync(new ListForecastsQuery(projectId, page, pageSize), ct)).ToActionResult(this);

    /// <summary>One of your forecasts, in its latest revision.</summary>
    [HttpGet("{forecastId:guid}", Name = "getForecast")]
    [ProducesResponseType<ForecastDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        Guid projectId,
        Guid forecastId,
        [FromServices] IQueryHandler<GetForecastQuery, ForecastDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetForecastQuery(projectId, forecastId), ct)).ToActionResult(this);

    /// <summary>
    /// Calculates the forecast again from what you did to the analogs: exclude some, add issues of your own.
    /// The body is the <b>complete</b> state of those actions, not a change: send the state you want, and an empty body cancels all of them.
    /// The result is a new revision whose <c>previous</c> holds the numbers it replaced. It uses the parameters and the moment of the
    /// original forecast with the current history. Known limitation: when the recalculation ends in a refusal (<c>abstained</c>) your
    /// actions are not stored, only the nearest issues are; keep the state on your side and send it again to change it.
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [RequestBodyLimit(256)]
    [HttpPost("{forecastId:guid}/recalculate", Name = "recalculateForecast")]
    [EndpointDescription("Calculates the forecast again from what the user did to the analogs: excluded, forced (issues of their own) and userEstimateMinutes. The body is the complete state of those actions, not a change: send the state you want; a missing list is empty, so an empty body cancels all earlier actions. The result is a new revision whose previous holds the numbers it replaced. It uses the parameters and the moment (asOf) of the original forecast with the current history. Known limitation: when the recalculation ends in a refusal (status abstained) the actions are not stored, only the nearest issues are; keep the state on the client and send it again to change it. Unknown ids in excluded are ignored; forced ids must be in the history (not_found) and completed before asOf (completed_after_as_of).")]
    [ProducesResponseType<ForecastDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Recalculate(
        Guid projectId,
        Guid forecastId,
        [FromBody] RecalculateForecastRequest request,
        [FromServices] ICommandHandler<RecalculateForecastCommand, ForecastDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(
            new RecalculateForecastCommand(
                projectId,
                forecastId,
                request.Excluded?.Select(item => new ExcludedAnalogInput(item.IssueId, item.Reason, item.Note)).ToList(),
                request.Forced,
                request.UserEstimateMinutes),
            ct)).ToActionResult(this);

    /// <summary>
    /// Says which issue of the tracker this forecast was for, so that when the issue is completed its real active time appears next to the
    /// forecast ("plan / fact"). The key must belong to the project (<c>issueKey: wrong_project</c>) and exist in the tracker (<c>not_found</c>); an issue
    /// that Planner has not imported yet is linked by its key and found by the next import. You can link again to another issue until the forecast has an
    /// actual time (<c>409 forecast.already_resolved</c> after that). Only for your own forecasts.
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [HttpPut("{forecastId:guid}/link", Name = "linkForecast")]
    [ProducesResponseType<ForecastDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Link(
        Guid projectId,
        Guid forecastId,
        [FromBody] LinkForecastRequest request,
        [FromServices] ICommandHandler<LinkForecastCommand, ForecastDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new LinkForecastCommand(projectId, forecastId, request.IssueKey), ct)).ToActionResult(this);

    /// <summary>
    /// Creates an issue in the tracker from your forecast and links the forecast to it. Only the title (or <c>summary</c>), the description,
    /// the type, the components and the labels leave Planner, unless you ask for your estimate or the range too.
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [RequestBodyLimit(256)]
    [HttpPost("{forecastId:guid}/tracker-issue", Name = "createForecastTrackerIssue")]
    [EndpointDescription("Creates an issue in the tracker of the project from your own forecast and links the forecast to it (linkedSource: created). The owner of the project's connection must have allowed it (403 tracker.issue_creation_disabled otherwise); the issue is made in their name. By default only summary, description, issue type, components and labels are sent; includeEstimate writes your estimate as the original estimate, includeForecastRange appends one line about the range to the description (in Ukrainian; it becomes part of the text of the issue). Refused: a forecast that is a refusal (409 forecast.refused) or already linked (409 forecast.already_linked). While a creation for this forecast is running, another request is refused at once (409 forecast.creation_in_progress) and does not reach the tracker. 502 tracker.request_not_sent: the creating request never left Planner, nothing was created, send it again.tracker.validation_failed carries trackerMessages, tracker.issue_type_not_found carries availableIssueTypes. 502 tracker.unavailable or tracker.bad_response: the issue may exist, look in the tracker before trying again. 409 forecast.issue_created_not_linked: the issue exists (issueKey), link it by hand and do not create it again.")]
    [ProducesResponseType<CreatedTrackerIssueDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateTrackerIssue(
        Guid projectId,
        Guid forecastId,
        [FromBody] CreateTrackerIssueRequest request,
        [FromServices] ICommandHandler<CreateTrackerIssueCommand, CreatedTrackerIssueDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(
            new CreateTrackerIssueCommand(
                projectId,
                forecastId,
                request.Summary,
                request.Description,
                request.IssueTypeName,
                request.IncludeEstimate,
                request.IncludeForecastRange),
            ct)).ToCreatedResult(this);

    /// <summary>Takes the link away. Refused after the forecast got its actual time (<c>409 forecast.already_resolved</c>); a forecast that is not linked is returned unchanged.</summary>
    [HttpDelete("{forecastId:guid}/link", Name = "unlinkForecast")]
    [ProducesResponseType<ForecastDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Unlink(
        Guid projectId,
        Guid forecastId,
        [FromServices] ICommandHandler<UnlinkForecastCommand, ForecastDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new UnlinkForecastCommand(projectId, forecastId), ct)).ToActionResult(this);
}
