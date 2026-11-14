using System.Text.Json;
using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Sync;
using Planner.Domain.Auditing;
using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

/// <summary>A range of story points (inclusive) and its level. Every part is nullable so that a missing one is reported, not guessed.</summary>
public sealed record ComplexityRuleInput(decimal? From, decimal? To, int? Level);

public sealed record UpdateComplexityMappingCommand(Guid ProjectId, IReadOnlyList<ComplexityRuleInput>? Rules) : ICommand<ComplexityMappingUpdateDto>;

/// <summary>The mapping as stored (form of docs/DATABASE.md 4.3.2) and its version (<c>complexity_mapping_version</c>).</summary>
public sealed record ComplexityMappingUpdateDto : ComplexityMappingDto
{
    public ComplexityMappingUpdateDto(ComplexityMappingDto mapping, int version)
        : base(mapping)
    {
        Version = version;
    }

    public int Version { get; init; }
}

public sealed class UpdateComplexityMappingValidator : AbstractValidator<UpdateComplexityMappingCommand>
{
    public UpdateComplexityMappingValidator()
    {
        // An empty list would switch complexity off, which is not an option: every forecast would lose that feature silently.
        RuleFor(x => x.Rules)
            .Cascade(CascadeMode.Stop)
            .Must(rules => rules is { Count: > 0 }).WithErrorCode("required")
            .Must(rules => rules!.Count <= ComplexityMapping.MaxRules).WithErrorCode("too_many")
            .Must(rules => rules!.All(rule => rule is { From: not null, To: not null, Level: not null })).WithErrorCode("invalid");
    }
}

/// <summary>
/// Replaces the story points → complexity mapping with rules written by hand (source <c>manual</c>). Gaps between ranges are allowed
/// (their story points have no complexity). The same rules again change nothing. A change raises the mapping and index versions, is audited
/// (counts and source only, never the rules) and, once committed, asks for the stored issues to get their complexity again: the tracker
/// is not involved and active time does not change.
/// </summary>
public sealed class UpdateComplexityMappingHandler(
    IProjectAccess access,
    IProjectRepository projects,
    IAuditLog audit,
    IUnitOfWork unitOfWork,
    IRecomputeRequester recompute,
    TimeProvider timeProvider) : ICommandHandler<UpdateComplexityMappingCommand, ComplexityMappingUpdateDto>
{
    public async Task<Result<ComplexityMappingUpdateDto>> HandleAsync(UpdateComplexityMappingCommand command, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(command.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        var project = await projects.GetAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var now = timeProvider.GetUtcNow();
        var rules = command.Rules!.Select(rule => new ComplexityRule(rule.From!.Value, rule.To!.Value, rule.Level!.Value));
        if (!ComplexityMapping.TryCreate(ComplexitySource.Manual, now, rules, out var mapping, out var violations))
        {
            return RulesError(violations);
        }

        // Rules are compared, not the whole mapping: the source and the time it was built differ even when the user sent the same rules.
        if (project.ComplexityMapping.Rules.SequenceEqual(mapping.Rules))
        {
            return Result(project);
        }

        var before = Describe(project.ComplexityMapping);
        project.ChangeComplexityMapping(mapping, now);
        audit.Record(new AuditRecord(
            AuditActions.ComplexityMappingChanged,
            project.Id,
            "project",
            project.Id.ToString(),
            new Dictionary<string, object?> { ["before"] = before, ["after"] = Describe(project.ComplexityMapping) }));

        unitOfWork.OnCommitted(token => recompute.RequestAsync(project.Id, token));
        return Result(project);
    }

    private static ComplexityMappingUpdateDto Result(Project project)
        => new(ComplexityMappingDto.From(project.ComplexityMapping), project.ComplexityMappingVersion);

    private static Dictionary<string, object?> Describe(ComplexityMapping mapping) => new()
    {
        ["ruleCount"] = mapping.Rules.Count,
        ["source"] = JsonNamingPolicy.CamelCase.ConvertName(mapping.Source.ToString()),
    };

    // The domain names the rule that is wrong (rules[2].level); the API reports the codes on the field "rules" (docs/error-codes.md).
    private static Error RulesError(IReadOnlyList<Violation> violations)
        => Error.Validation(
            "validation.failed",
            new Dictionary<string, string[]> { ["rules"] = [.. violations.Select(violation => violation.Code).Distinct()] });
}
