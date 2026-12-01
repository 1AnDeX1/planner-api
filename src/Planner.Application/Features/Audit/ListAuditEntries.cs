using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;

namespace Planner.Application.Features.Audit;

public sealed record AuditActorDto(Guid UserId, string DisplayName);

/// <summary>
/// One administrative action. <c>Actor</c> is null when the user has been deleted. <c>Details</c> holds codes, ids and counts only:
/// never an address, a secret, the rules of a complexity mapping or the text of an issue.
/// </summary>
public sealed record AuditEntryDto(
    long Id,
    DateTimeOffset At,
    string Action,
    string TargetType,
    string? TargetId,
    AuditActorDto? Actor,
    IReadOnlyDictionary<string, object?>? Details);

/// <summary>
/// What a team lead may see of the audit log: administrative actions of the project only (white list). Entries about forecasts and analogs
/// and about linking tracker accounts describe what individual people did and are private to them: they are never returned.
/// </summary>
public static class AuditVisibility
{
    public static IReadOnlyList<string> ProjectActions { get; } =
    [
        AuditActions.ProjectCreated,
        AuditActions.ProjectDeleted,
        AuditActions.ComplexityMappingChanged,
        AuditActions.ParametersChanged,
        AuditActions.MemberAdded,
        AuditActions.MemberRoleChanged,
        AuditActions.MemberRemoved,
        AuditActions.SyncRequested,
        AuditActions.SyncScheduleChanged,
    ];
}

/// <summary>Filters are optional: <c>action</c> (one of the visible actions), <c>from</c> (inclusive) and <c>to</c> (exclusive), UTC.</summary>
public sealed record ListAuditEntriesQuery(
    Guid ProjectId,
    int Page,
    int PageSize,
    string? Action,
    DateTimeOffset? From,
    DateTimeOffset? To) : IQuery<PagedResult<AuditEntryDto>>;

public sealed class ListAuditEntriesValidator : AbstractValidator<ListAuditEntriesQuery>
{
    public const int MaxPageSize = 100;

    public ListAuditEntriesValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).WithErrorCode("out_of_range");
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize).WithErrorCode("out_of_range");

        // An action that is not visible is refused alike whether it exists (prediction.created) or not.
        RuleFor(x => x.Action)
            .Must(action => AuditVisibility.ProjectActions.Contains(action!, StringComparer.Ordinal))
            .WithErrorCode("invalid")
            .When(x => x.Action is not null);
    }
}

public sealed class ListAuditEntriesHandler : IQueryHandler<ListAuditEntriesQuery, PagedResult<AuditEntryDto>>
{
    private readonly IProjectAccess _access;
    private readonly IAuditQueries _queries;

    public ListAuditEntriesHandler(IProjectAccess access, IAuditQueries queries)
    {
        _access = access;
        _queries = queries;
    }

    public async Task<Result<PagedResult<AuditEntryDto>>> HandleAsync(ListAuditEntriesQuery query, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        return Result.Success(await _queries.ListAsync(
            query.ProjectId,
            AuditVisibility.ProjectActions,
            query.Action,
            query.From?.ToUniversalTime(),
            query.To?.ToUniversalTime(),
            query.Page,
            query.PageSize,
            ct));
    }
}
