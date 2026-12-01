namespace Planner.WebApi.Contracts.SprintPlans;

/// <summary>
/// Body of <c>POST /projects/{projectId}/sprint-plans</c> and of <c>PUT …/{planId}</c> (the complete new state of the plan).
/// <c>forecastIds</c> are your own forecasts of the project, 1 to 50, in the order of priority; <c>capacityMinutes</c> is the capacity of the
/// sprint. <c>confidence</c> is 0.5, 0.7, 0.85 (the default) or 0.95; <c>iterations</c> 2 000 to 50 000 (10 000 by default).
/// </summary>
public sealed record SaveSprintPlanRequest(
    string? Name,
    int? CapacityMinutes,
    double? Confidence,
    int? Iterations,
    IReadOnlyList<Guid>? ForecastIds);

/// <summary>Body of <c>POST /projects/{projectId}/sprint-plans/preview</c>: the same as saving a plan, without a name (one that is sent is ignored).</summary>
public sealed record PreviewSprintPlanRequest(
    int? CapacityMinutes,
    double? Confidence,
    int? Iterations,
    IReadOnlyList<Guid>? ForecastIds);
