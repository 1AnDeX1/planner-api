using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Sprints;

namespace Planner.Application.Features.SprintPlans;

public static class SprintPlanErrors
{
    /// <summary>No such plan of yours in the project (somebody else's is the same answer).</summary>
    public const string NotFoundCode = "sprint_plan.not_found";

    public const string NameTakenCode = "sprint_plan.name_taken";

    /// <summary>None of the tasks has a sample to draw from; the problem lists them in <c>excluded</c>.</summary>
    public const string NoForecastableItemsCode = "sprint_plan.no_forecastable_items";

    public const string TooManyItemsCode = "sprint_plan.too_many_items";

    public const string InvalidCapacityCode = "sprint_plan.invalid_capacity";
}

/// <summary>What a request says about the tasks of a plan, saved or not.</summary>
public interface ISprintTasks
{
    Guid ProjectId { get; }

    int? CapacityMinutes { get; }

    /// <summary>0.5, 0.7, 0.85 (the default) or 0.95.</summary>
    double? Confidence { get; }

    /// <summary>2 000 to 50 000; 10 000 by default.</summary>
    int? Iterations { get; }

    /// <summary>Your forecasts, 1 to 50, in the order of priority.</summary>
    IReadOnlyList<Guid>? ForecastIds { get; }
}

/// <summary>
/// The field rules of the tasks. The capacity and the number of tasks have codes of their own (<c>sprint_plan.invalid_capacity</c>,
/// <c>sprint_plan.too_many_items</c>) and are checked by the use case.
/// </summary>
public abstract class SprintTasksValidator<TRequest> : AbstractValidator<TRequest>
    where TRequest : ISprintTasks
{
    protected SprintTasksValidator()
    {
        RuleFor(x => x.Confidence)
            .Must(value => value is null || SprintPlanRules.Confidences.Contains(value.Value))
            .WithErrorCode("invalid");

        RuleFor(x => x.Iterations)
            .InclusiveBetween(SprintPlanRules.MinIterations, SprintPlanRules.MaxIterations)
            .WithErrorCode("out_of_range");

        RuleFor(x => x.ForecastIds)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .Must(ids => ids!.Distinct().Count() == ids!.Count).WithErrorCode("duplicate");
    }
}

/// <summary>The steps every use case of a plan shares: the settings, the forecasts behind the ids, and whether there is anything to calculate.</summary>
internal static class SprintPlanSupport
{
    /// <summary>The settings of a validated request, or the error of its capacity or of its number of tasks.</summary>
    public static Result<SprintPlanSettings> Settings(ISprintTasks request)
    {
        if (request.CapacityMinutes is not { } capacity || capacity <= 0)
        {
            return Error.Validation(
                SprintPlanErrors.InvalidCapacityCode,
                new Dictionary<string, string[]> { ["capacityMinutes"] = [request.CapacityMinutes is null ? "required" : "out_of_range"] });
        }

        if (request.ForecastIds!.Count > SprintPlanRules.MaxItems)
        {
            return Error.Validation(
                SprintPlanErrors.TooManyItemsCode,
                new Dictionary<string, string[]> { ["forecastIds"] = ["too_many"] });
        }

        return new SprintPlanSettings(
            capacity,
            request.Confidence ?? SprintPlanRules.DefaultConfidence,
            request.Iterations ?? SprintPlanRules.DefaultIterations);
    }

    /// <summary>
    /// The user's forecasts behind the ids, in the order asked for. An id that is not a forecast of this user in this project is
    /// <c>forecast.not_found</c>; when none of them has a sample the answer is <c>sprint_plan.no_forecastable_items</c> with the reasons.
    /// </summary>
    public static async Task<Result<IReadOnlyList<SprintCandidate>>> CandidatesAsync(
        ISprintPlanQueries queries,
        ProjectMembership member,
        IReadOnlyList<Guid> forecastIds,
        CancellationToken ct)
    {
        var found = (await queries.ListCandidatesAsync(member.ProjectId, member.UserId, forecastIds, ct))
            .ToDictionary(candidate => candidate.ForecastId);
        if (forecastIds.Any(id => !found.ContainsKey(id)))
        {
            return Error.NotFound(ForecastErrors.NotFoundCode);
        }

        IReadOnlyList<SprintCandidate> ordered = [.. forecastIds.Select(id => found[id])];
        if (!SprintComputation.HasForecastable(ordered))
        {
            return Error.Conflict(SprintPlanErrors.NoForecastableItemsCode)
                .With(ProblemExtensionNames.Excluded, SprintPlanMapper.Map(SprintComputation.Exclusions(ordered)));
        }

        return Result.Success(ordered);
    }

    /// <summary>Whether the forecasts of a stored plan have changed since it was computed.</summary>
    public static async Task<bool> IsStaleAsync(ISprintPlanQueries queries, ProjectMembership member, SprintPlan plan, CancellationToken ct)
        => plan.IsStale(await queries.ListCandidatesAsync(member.ProjectId, member.UserId, plan.ForecastIds, ct));
}
