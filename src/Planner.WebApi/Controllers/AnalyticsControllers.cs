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

    /// <summary>The distribution of actual / P50 over the forecasts of the project that have an actual time. Any member.</summary>
    [EndpointDescription("How the actual times compare with the medians of the forecasts: a histogram of actual / P50 in logarithmic buckets (edges from 1/4 to 4, each a factor of the square root of 2), the median ratio (above 1: the tasks took longer than forecast) and the share inside [P15, P85]. All the forecasts of the project with an actual time, of the calendar months that at least minAuthors different authors made (the months the trust page shows); status is ok, noData or hidden. Any member can read it; it contains no author, no issue key and no forecast.")]
    [HttpGet("analytics/calibration", Name = "getCalibrationAnalytics")]
    [ProducesResponseType<CalibrationDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCalibration(
        Guid projectId,
        [FromServices] IQueryHandler<GetCalibrationAnalyticsQuery, CalibrationDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetCalibrationAnalyticsQuery(projectId), ct)).ToActionResult(this);

    /// <summary>The accuracy of the forecasts by issue type; small groups are hidden. Any member.</summary>
    [EndpointDescription("For each issue type: the number of forecasts with an actual time, the share inside [P15, P85] and the median of actual / P50, over the same forecasts as the calibration. A type made by fewer than minAuthors different authors is hidden with every number null; so is the smallest of the others when showing it would let a hidden one be worked out from the calibration. There is no total. Any member can read it.")]
    [HttpGet("analytics/by-type", Name = "getTypeAnalytics")]
    [ProducesResponseType<TypeAnalyticsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByType(
        Guid projectId,
        [FromServices] IQueryHandler<GetTypeAnalyticsQuery, TypeAnalyticsDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetTypeAnalyticsQuery(projectId), ct)).ToActionResult(this);

    /// <summary>How much data each issue type has and how often its forecasts are refused. Team leads only.</summary>
    [TeamLeadOnly]
    [EndpointDescription("For each issue type: the number of usable issues, the median and the quartiles of their time, and the shares of its forecasts that were refused, by reason. The times are hidden when fewer than minPeople different people worked on the issues; the forecasts when fewer than minPeople different authors made them. No personal data. Team leads only.")]
    [HttpGet("analytics/data-coverage", Name = "getDataCoverageAnalytics")]
    [ProducesResponseType<DataCoverageDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDataCoverage(
        Guid projectId,
        [FromServices] IQueryHandler<GetDataCoverageAnalyticsQuery, DataCoverageDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetDataCoverageAnalyticsQuery(projectId), ct)).ToActionResult(this);

    /// <summary>The system's P50 against the human estimate on the latest completed issues (a backtest). Team leads only.</summary>
    [TeamLeadOnly]
    [EndpointDescription("A backtest on up to 200 latest completed issues that have a logged time and an original estimate above zero: the median relative error of the system's P50, the median relative error of the estimate, and the share of issues where P50 is closer to the actual time; n issues got a forecast. insufficientData below minSamples compared issues; hidden when fewer than minPeople different people worked on them. It uses the present model, like the historical coverage of the trust page. About issues, never about people. Team leads only.")]
    [HttpGet("analytics/system-vs-human", Name = "getSystemVsHumanAnalytics")]
    [ProducesResponseType<SystemVsHumanDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSystemVsHuman(
        Guid projectId,
        [FromServices] IQueryHandler<GetSystemVsHumanAnalyticsQuery, SystemVsHumanDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetSystemVsHumanAnalyticsQuery(projectId), ct)).ToActionResult(this);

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
