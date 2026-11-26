using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Sync;

public sealed record ListSyncRunsQuery(Guid ProjectId, int Page, int PageSize) : IQuery<PagedResult<SyncRunDto>>;

public sealed class ListSyncRunsValidator : AbstractValidator<ListSyncRunsQuery>
{
    public const int MaxPageSize = 100;

    public ListSyncRunsValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).WithErrorCode("out_of_range");
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize).WithErrorCode("out_of_range");
    }
}

/// <summary>The runs of a project, for its team lead.</summary>
public sealed class ListSyncRunsHandler : IQueryHandler<ListSyncRunsQuery, PagedResult<SyncRunDto>>
{
    private readonly IProjectAccess _access;
    private readonly ISyncRunQueries _queries;

    public ListSyncRunsHandler(IProjectAccess access, ISyncRunQueries queries)
    {
        _access = access;
        _queries = queries;
    }

    public async Task<Result<PagedResult<SyncRunDto>>> HandleAsync(ListSyncRunsQuery query, CancellationToken ct)
    {
        var teamLead = await _access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        return Result.Success(await _queries.ListAsync(query.ProjectId, query.Page, query.PageSize, ct));
    }
}
