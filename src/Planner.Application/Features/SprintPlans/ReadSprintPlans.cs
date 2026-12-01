using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Sprints;

namespace Planner.Application.Features.SprintPlans;

public sealed record GetSprintPlanQuery(Guid ProjectId, Guid PlanId) : IQuery<SprintPlanDto>;

/// <summary>A plan, for its owner only, with its stored result and whether the forecasts have changed since.</summary>
public sealed class GetSprintPlanHandler : IQueryHandler<GetSprintPlanQuery, SprintPlanDto>
{
    private readonly IProjectAccess _access;
    private readonly ISprintPlanRepository _plans;
    private readonly ISprintPlanQueries _queries;

    public GetSprintPlanHandler(IProjectAccess access, ISprintPlanRepository plans, ISprintPlanQueries queries)
    {
        _access = access;
        _plans = plans;
        _queries = queries;
    }

    public async Task<Result<SprintPlanDto>> HandleAsync(GetSprintPlanQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var plan = await _plans.GetOwnedAsync(query.ProjectId, query.PlanId, member.Value.UserId, track: false, ct);
        if (plan is null)
        {
            return Error.NotFound(SprintPlanErrors.NotFoundCode);
        }

        return SprintPlanMapper.Map(plan, await SprintPlanSupport.IsStaleAsync(_queries, member.Value, plan, ct));
    }
}

public sealed record ListSprintPlansQuery(Guid ProjectId, int Page, int PageSize) : IQuery<PagedResult<SprintPlanListItemDto>>;

public sealed class ListSprintPlansValidator : AbstractValidator<ListSprintPlansQuery>
{
    public const int MaxPageSize = 100;

    public ListSprintPlansValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).WithErrorCode("out_of_range");
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize).WithErrorCode("out_of_range");
    }
}

/// <summary>The caller's own plans in the project, the most recently changed first.</summary>
public sealed class ListSprintPlansHandler : IQueryHandler<ListSprintPlansQuery, PagedResult<SprintPlanListItemDto>>
{
    private readonly IProjectAccess _access;
    private readonly ISprintPlanQueries _queries;

    public ListSprintPlansHandler(IProjectAccess access, ISprintPlanQueries queries)
    {
        _access = access;
        _queries = queries;
    }

    public async Task<Result<PagedResult<SprintPlanListItemDto>>> HandleAsync(ListSprintPlansQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var page = await _queries.ListAsync(query.ProjectId, member.Value.UserId, query.Page, query.PageSize, ct);

        // The forecasts of all plans of the page in one query, then the staleness of each plan from them.
        var ids = page.Items.SelectMany(plan => plan.ForecastIds).Distinct().ToArray();
        var candidates = ids.Length == 0
            ? new Dictionary<Guid, SprintCandidate>()
            : (await _queries.ListCandidatesAsync(query.ProjectId, member.Value.UserId, ids, ct)).ToDictionary(candidate => candidate.ForecastId);

        return Result.Success(new PagedResult<SprintPlanListItemDto>(
            [
                .. page.Items.Select(plan => new SprintPlanListItemDto(
                    plan.Id,
                    plan.Name,
                    plan.CapacityMinutes,
                    plan.Confidence,
                    plan.ForecastIds.Count,
                    plan.Result.P50Minutes,
                    plan.Result.P85Minutes,
                    plan.Result.FitProbability,
                    plan.Result.RecommendedCount,
                    SprintComputation.InputHash([.. plan.ForecastIds.Where(candidates.ContainsKey).Select(id => candidates[id])]) != plan.InputHash,
                    plan.UpdatedAt,
                    plan.ComputedAt)),
            ],
            page.Page,
            page.PageSize,
            page.TotalCount));
    }
}

/// <summary>
/// "What if": the answer a plan of these tasks would have, without saving anything. The same seed as a saved plan, so saving the same tasks
/// gives the same numbers.
/// </summary>
public sealed record PreviewSprintPlanQuery(
    Guid ProjectId,
    int? CapacityMinutes,
    double? Confidence,
    int? Iterations,
    IReadOnlyList<Guid>? ForecastIds) : IQuery<SprintPlanPreviewDto>, ISprintTasks;

public sealed class PreviewSprintPlanValidator : SprintTasksValidator<PreviewSprintPlanQuery>;

public sealed class PreviewSprintPlanHandler : IQueryHandler<PreviewSprintPlanQuery, SprintPlanPreviewDto>
{
    private readonly IProjectAccess _access;
    private readonly ISprintPlanQueries _queries;

    public PreviewSprintPlanHandler(IProjectAccess access, ISprintPlanQueries queries)
    {
        _access = access;
        _queries = queries;
    }

    public async Task<Result<SprintPlanPreviewDto>> HandleAsync(PreviewSprintPlanQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var settings = SprintPlanSupport.Settings(query);
        if (settings.IsFailure)
        {
            return settings.Error!;
        }

        var candidates = await SprintPlanSupport.CandidatesAsync(_queries, member.Value, query.ForecastIds!, ct);
        if (candidates.IsFailure)
        {
            return candidates.Error!;
        }

        var result = SprintComputation.Compute(candidates.Value, settings.Value, SprintPlanRules.DefaultSeed);

        return new SprintPlanPreviewDto(
            settings.Value.CapacityMinutes,
            settings.Value.Confidence,
            settings.Value.Iterations,
            SprintPlanMapper.Map(result));
    }
}
