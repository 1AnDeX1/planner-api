using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Sprints;

namespace Planner.Application.Features.SprintPlans;

/// <summary>
/// The <b>complete</b> new state of a plan (name, capacity, confidence, iterations, tasks and their order); a missing confidence or number of
/// iterations means the default. The plan is calculated again.
/// </summary>
public sealed record UpdateSprintPlanCommand(
    Guid ProjectId,
    Guid PlanId,
    string? Name,
    int? CapacityMinutes,
    double? Confidence,
    int? Iterations,
    IReadOnlyList<Guid>? ForecastIds) : ICommand<SprintPlanDto>, ISprintTasks;

public sealed class UpdateSprintPlanValidator : SprintTasksValidator<UpdateSprintPlanCommand>
{
    public UpdateSprintPlanValidator()
    {
        RuleFor(x => x.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .Must(name => name!.Trim().Length <= SprintPlanRules.MaxNameLength).WithErrorCode("too_long");
    }
}

public sealed class UpdateSprintPlanHandler : ICommandHandler<UpdateSprintPlanCommand, SprintPlanDto>
{
    private readonly IProjectAccess _access;
    private readonly ISprintPlanRepository _plans;
    private readonly ISprintPlanQueries _queries;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _timeProvider;

    public UpdateSprintPlanHandler(
        IProjectAccess access,
        ISprintPlanRepository plans,
        ISprintPlanQueries queries,
        IAuditLog audit,
        TimeProvider timeProvider)
    {
        _access = access;
        _plans = plans;
        _queries = queries;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    public async Task<Result<SprintPlanDto>> HandleAsync(UpdateSprintPlanCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var plan = await _plans.GetOwnedAsync(command.ProjectId, command.PlanId, member.Value.UserId, track: true, ct);
        if (plan is null)
        {
            return Error.NotFound(SprintPlanErrors.NotFoundCode);
        }

        var settings = SprintPlanSupport.Settings(command);
        if (settings.IsFailure)
        {
            return settings.Error!;
        }

        var candidates = await SprintPlanSupport.CandidatesAsync(_queries, member.Value, command.ForecastIds!, ct);
        if (candidates.IsFailure)
        {
            return candidates.Error!;
        }

        var name = command.Name!.Trim();
        if (await _plans.NameExistsAsync(command.ProjectId, member.Value.UserId, name, plan.Id, ct))
        {
            return Error.Conflict(SprintPlanErrors.NameTakenCode);
        }

        var before = plan.ForecastIds;
        plan.Update(name, settings.Value, candidates.Value, _timeProvider.GetUtcNow());
        if (!before.SequenceEqual(plan.ForecastIds))
        {
            await _plans.ReplaceItemsAsync(plan.Id, plan.Items, ct);
        }

        _audit.Record(SprintPlanAudit.Of(AuditActions.SprintPlanUpdated, plan));

        return SprintPlanMapper.Map(plan, isStale: false);
    }
}
