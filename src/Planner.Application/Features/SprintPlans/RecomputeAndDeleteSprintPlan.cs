using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;

namespace Planner.Application.Features.SprintPlans;

/// <summary>Calculates a stored plan again from the current forecasts of its tasks.</summary>
public sealed record RecomputeSprintPlanCommand(Guid ProjectId, Guid PlanId) : ICommand<SprintPlanDto>;

public sealed class RecomputeSprintPlanHandler : ICommandHandler<RecomputeSprintPlanCommand, SprintPlanDto>
{
    private readonly IProjectAccess _access;
    private readonly ISprintPlanRepository _plans;
    private readonly ISprintPlanQueries _queries;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _timeProvider;

    public RecomputeSprintPlanHandler(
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

    public async Task<Result<SprintPlanDto>> HandleAsync(RecomputeSprintPlanCommand command, CancellationToken ct)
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

        var candidates = await SprintPlanSupport.CandidatesAsync(_queries, member.Value, plan.ForecastIds, ct);
        if (candidates.IsFailure)
        {
            return candidates.Error!;
        }

        // The tasks stay as they are, so only the plan itself is written.
        plan.Recompute(candidates.Value, _timeProvider.GetUtcNow());

        _audit.Record(SprintPlanAudit.Of(AuditActions.SprintPlanUpdated, plan));

        return SprintPlanMapper.Map(plan, isStale: false);
    }
}

public sealed record DeleteSprintPlanCommand(Guid ProjectId, Guid PlanId) : ICommand<Unit>;

public sealed class DeleteSprintPlanHandler : ICommandHandler<DeleteSprintPlanCommand, Unit>
{
    private readonly IProjectAccess _access;
    private readonly ISprintPlanRepository _plans;
    private readonly IAuditLog _audit;

    public DeleteSprintPlanHandler(IProjectAccess access, ISprintPlanRepository plans, IAuditLog audit)
    {
        _access = access;
        _plans = plans;
        _audit = audit;
    }

    public async Task<Result<Unit>> HandleAsync(DeleteSprintPlanCommand command, CancellationToken ct)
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

        _audit.Record(SprintPlanAudit.Of(AuditActions.SprintPlanDeleted, plan));
        _plans.Remove(plan);

        return Result.Success(Unit.Value);
    }
}
