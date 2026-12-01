using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Application.Common;
using Planner.Application.Features.SprintPlans;
using Planner.WebApi.Contracts.SprintPlans;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.Extensions.RateLimiting;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>
/// Sprint plans: your forecasts in the order of priority, a capacity, and the sum of the forecasts (a simulation, because percentiles cannot be
/// added). A plan belongs to its owner: nobody else can read or change it, a team lead included (the answer is then <c>404 sprint_plan.not_found</c>).
/// </summary>
[Route("projects/{projectId:guid}/sprint-plans")]
public sealed class SprintPlansController : ApiControllerBase
{
    /// <summary>Your own plans in the project, the most recently changed first.</summary>
    [HttpGet(Name = "listSprintPlans")]
    [ProducesResponseType<PagedResult<SprintPlanListItemDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        Guid projectId,
        [FromServices] IQueryHandler<ListSprintPlansQuery, PagedResult<SprintPlanListItemDto>> handler,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
        => (await handler.HandleAsync(new ListSprintPlansQuery(projectId, page, pageSize), ct)).ToActionResult(this);

    /// <summary>Saves a new plan and calculates it.</summary>
    [RequestBodyLimit(64)]
    [HttpPost(Name = "createSprintPlan")]
    [EndpointDescription("Saves a plan of a sprint and calculates it: forecastIds are your own forecasts of the project (1 to 50) in the order of priority, capacityMinutes the capacity, confidence the chance of fitting the recommendation must reach (0.5, 0.7, 0.85 by default, 0.95), iterations the number of iterations of the simulation (2 000 to 50 000, 10 000 by default). The answer has the range P15-P50-P85 of the sum, its mean, pFit (the chance that the sum fits into the capacity), pFitPrefix (the same for the first 1, 2, … tasks), recommendedCount (the longest prefix whose pFit is at least the confidence; 0 if none), the tasks one by one with their share of the variance, your own estimates added up, and points of the distribution of the sum. The tasks are taken as independent. Forecasts that are a refusal or were saved without a sample (before this feature: calculate them again) are listed in excluded and take no part; when no forecast can take part the answer is 409 sprint_plan.no_forecastable_items with the same list. A plan with one task has exactly the range of its forecast. Codes: 400 sprint_plan.invalid_capacity, 400 sprint_plan.too_many_items, 404 forecast.not_found (not your forecast in this project), 409 sprint_plan.name_taken.")]
    [ProducesResponseType<SprintPlanDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        Guid projectId,
        [FromBody] SaveSprintPlanRequest request,
        [FromServices] ICommandHandler<CreateSprintPlanCommand, SprintPlanDto> handler,
        CancellationToken ct)
    {
        var result = await handler.HandleAsync(
            new CreateSprintPlanCommand(
                projectId,
                request.Name,
                request.CapacityMinutes,
                request.Confidence,
                request.Iterations,
                request.ForecastIds),
            ct);

        return result.ToCreatedAtRouteResult(this, "getSprintPlan", plan => new { projectId, planId = plan.Id });
    }

    /// <summary>"What if": the answer a plan of these forecasts would have. Nothing is saved.</summary>
    [EnableRateLimiting(RateLimitPolicies.SprintPreview)]
    [RequestBodyLimit(64)]
    [HttpPost("preview", Name = "previewSprintPlan")]
    [EndpointDescription("What a plan of these forecasts would answer, without saving anything: the same body as saving a plan (without a name), the same calculation and the same numbers as the saved plan of the same body. The same codes as createSprintPlan, apart from the name.")]
    [ProducesResponseType<SprintPlanPreviewDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Preview(
        Guid projectId,
        [FromBody] PreviewSprintPlanRequest request,
        [FromServices] IQueryHandler<PreviewSprintPlanQuery, SprintPlanPreviewDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(
            new PreviewSprintPlanQuery(projectId, request.CapacityMinutes, request.Confidence, request.Iterations, request.ForecastIds),
            ct)).ToActionResult(this);

    /// <summary>
    /// One of your plans with its stored result. <c>isStale</c> says that a forecast of the plan has changed since (its sample or your
    /// estimate): calculate the plan again.
    /// </summary>
    [HttpGet("{planId:guid}", Name = "getSprintPlan")]
    [ProducesResponseType<SprintPlanDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        Guid projectId,
        Guid planId,
        [FromServices] IQueryHandler<GetSprintPlanQuery, SprintPlanDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetSprintPlanQuery(projectId, planId), ct)).ToActionResult(this);

    /// <summary>Replaces the name, the capacity, the confidence, the iterations, the tasks and their order, and calculates the plan again.</summary>
    [RequestBodyLimit(64)]
    [HttpPut("{planId:guid}", Name = "updateSprintPlan")]
    [EndpointDescription("The complete new state of the plan, not a change: send everything; a missing confidence or number of iterations means the default. The plan is calculated again. The same codes as createSprintPlan, and 404 sprint_plan.not_found, 409 common.concurrency_conflict.")]
    [ProducesResponseType<SprintPlanDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(
        Guid projectId,
        Guid planId,
        [FromBody] SaveSprintPlanRequest request,
        [FromServices] ICommandHandler<UpdateSprintPlanCommand, SprintPlanDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(
            new UpdateSprintPlanCommand(
                projectId,
                planId,
                request.Name,
                request.CapacityMinutes,
                request.Confidence,
                request.Iterations,
                request.ForecastIds),
            ct)).ToActionResult(this);

    /// <summary>Calculates the plan again from the current forecasts of its tasks.</summary>
    [HttpPost("{planId:guid}/recompute", Name = "recomputeSprintPlan")]
    [EndpointDescription("Calculates the stored plan again from the current forecasts of its tasks: the same tasks in the same order, with the same capacity, confidence, iterations and seed. The forecasts themselves are not calculated again. Codes: 404 sprint_plan.not_found, 409 sprint_plan.no_forecastable_items (no task of the plan can take part any more: each forecast is a refusal or has no sample; they are listed in excluded and the stored plan does not change), 409 common.concurrency_conflict (the plan was changed by another request meanwhile; read it again and repeat).")]
    [ProducesResponseType<SprintPlanDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Recompute(
        Guid projectId,
        Guid planId,
        [FromServices] ICommandHandler<RecomputeSprintPlanCommand, SprintPlanDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new RecomputeSprintPlanCommand(projectId, planId), ct)).ToActionResult(this);

    /// <summary>Deletes the plan. The forecasts stay.</summary>
    [HttpDelete("{planId:guid}", Name = "deleteSprintPlan")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(
        Guid projectId,
        Guid planId,
        [FromServices] ICommandHandler<DeleteSprintPlanCommand, Unit> handler,
        CancellationToken ct)
    {
        // Typed as the non-generic Result so that success is 204 No Content, not 200 with an empty body.
        Result result = await handler.HandleAsync(new DeleteSprintPlanCommand(projectId, planId), ct);
        return result.ToActionResult(this);
    }
}
