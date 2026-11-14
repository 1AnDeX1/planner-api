using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions;
using Planner.Application.Common;
using Planner.Application.Features.Analytics;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>Your own profile of accuracy. Nobody else can ask for it: there is no parameter that names a user.</summary>
[Route("me/accuracy")]
public sealed class MeAccuracyController : ApiControllerBase
{
    /// <summary>
    /// How your own estimates and forecasts turned out in the project, as medians and shares. It needs a confirmed tracker account for the
    /// estimates and at least 5 samples for each part; otherwise the part says <c>notLinked</c> or <c>insufficientData</c> and has no numbers.
    /// A team lead gets their own numbers like anybody else.
    /// </summary>
    [HttpGet(Name = "getMyAccuracy")]
    [ProducesResponseType<AccuracyProfileDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        [FromServices] IQueryHandler<GetMyAccuracyQuery, AccuracyProfileDto> handler,
        CancellationToken ct,
        [FromQuery] Guid? projectId = null)
        => (await handler.HandleAsync(new GetMyAccuracyQuery(projectId), ct)).ToActionResult(this);
}

/// <summary>Numbers about the whole project that name nobody and hide every group that is too small.</summary>
[Route("projects/{projectId:guid}")]
public sealed class ProjectAnalyticsController : ApiControllerBase
{
    /// <summary>
    /// "Can I trust it": how often the real time fell into the forecast range, overall and by month, for the last <c>months</c> (1 to 24,
    /// 6 by default) calendar months. A group of fewer than <c>minAuthors</c> different authors is <c>hidden</c> and has no numbers.
    /// Any member can read it. It contains no author, no issue key and no forecast.
    /// </summary>
    [EndpointDescription("How often the real time fell into the forecast range [P15, P85], by calendar month and for the whole window, for the last months calendar months (1 to 24, 6 by default). A month made by fewer than minAuthors different authors is hidden: its name is returned and every number in it is null. The overall figures are made of the shown months only, so that overall minus the shown months says nothing about a hidden one; overallExcludesHiddenGroups says that some months were left out and hiddenGroupCount how many. Any member can read it; it contains no author, no issue key and no forecast.")]
    [HttpGet("trust", Name = "getTrust")]
    [ProducesResponseType<TrustDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTrust(
        Guid projectId,
        [FromServices] IQueryHandler<GetTrustQuery, TrustDto> handler,
        CancellationToken ct,
        [FromQuery] int? months = null)
        => (await handler.HandleAsync(new GetTrustQuery(projectId, months), ct)).ToActionResult(this);

    /// <summary>
    /// How well the team's estimates hold, by issue <c>type</c> or by <c>component</c> (an issue counts in each of its components). Team leads only.
    /// A group worked on by fewer than <c>minPersons</c> different people is <c>hidden</c>: every other field of it is null, counts included.
    /// </summary>
    [TeamLeadOnly]
    [HttpGet("analytics/estimation", Name = "getEstimationAnalytics")]
    [ProducesResponseType<EstimationAnalyticsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetEstimation(
        Guid projectId,
        [FromServices] IQueryHandler<GetEstimationAnalyticsQuery, EstimationAnalyticsDto> handler,
        CancellationToken ct,
        [FromQuery] string? groupBy = null)
        => (await handler.HandleAsync(new GetEstimationAnalyticsQuery(projectId, groupBy), ct)).ToActionResult(this);
}
