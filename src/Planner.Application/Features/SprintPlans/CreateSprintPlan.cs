using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Sprints;

namespace Planner.Application.Features.SprintPlans;

/// <summary>A new plan, calculated at once.</summary>
public sealed record CreateSprintPlanCommand(
    Guid ProjectId,
    string? Name,
    int? CapacityMinutes,
    double? Confidence,
    int? Iterations,
    IReadOnlyList<Guid>? ForecastIds) : ICommand<SprintPlanDto>, ISprintTasks;

public sealed class CreateSprintPlanValidator : SprintTasksValidator<CreateSprintPlanCommand>
{
    public CreateSprintPlanValidator()
    {
        RuleFor(x => x.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .Must(name => name!.Trim().Length <= SprintPlanRules.MaxNameLength).WithErrorCode("too_long");
    }
}

/// <summary>The audit log gets the number of tasks and never the name of the plan (it is the user's own text).</summary>
public sealed class CreateSprintPlanHandler : ICommandHandler<CreateSprintPlanCommand, SprintPlanDto>
{
    private readonly IProjectAccess _access;
    private readonly ISprintPlanRepository _plans;
    private readonly ISprintPlanQueries _queries;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _timeProvider;

    public CreateSprintPlanHandler(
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

    public async Task<Result<SprintPlanDto>> HandleAsync(CreateSprintPlanCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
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
        if (await _plans.NameExistsAsync(command.ProjectId, member.Value.UserId, name, exceptPlanId: null, ct))
        {
            return Error.Conflict(SprintPlanErrors.NameTakenCode);
        }

        var plan = SprintPlan.Create(
            command.ProjectId,
            member.Value.UserId,
            name,
            settings.Value,
            candidates.Value,
            _timeProvider.GetUtcNow());
        _plans.Add(plan);

        _audit.Record(SprintPlanAudit.Of(AuditActions.SprintPlanCreated, plan));

        // Just computed from these forecasts, so not stale.
        return SprintPlanMapper.Map(plan, isStale: false);
    }
}

internal static class SprintPlanAudit
{
    private const string TargetType = "sprint_plan";

    public static AuditRecord Of(string action, SprintPlan plan) => new(
        action,
        plan.ProjectId,
        TargetType,
        plan.Id.ToString(),
        new Dictionary<string, object?> { ["itemCount"] = plan.Items.Count });
}
