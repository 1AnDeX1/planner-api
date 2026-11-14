using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Projects;

public sealed record ListProjectsQuery(int Page, int PageSize) : IQuery<PagedResult<ProjectDto>>;

public sealed class ListProjectsValidator : AbstractValidator<ListProjectsQuery>
{
    public const int MaxPageSize = 100;

    public ListProjectsValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1).WithErrorCode("out_of_range");
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize).WithErrorCode("out_of_range");
    }
}

/// <summary>The projects the signed-in user belongs to, by name.</summary>
public sealed class ListProjectsHandler(
    ICurrentUser currentUser,
    IProjectQueries queries,
    ProjectDtoFactory dtos) : IQueryHandler<ListProjectsQuery, PagedResult<ProjectDto>>
{
    public async Task<Result<PagedResult<ProjectDto>>> HandleAsync(ListProjectsQuery query, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Error.Unauthorized(ProjectErrors.UnauthorizedCode);
        }

        var page = await queries.ListForUserAsync(userId, query.Page, query.PageSize, ct);

        var items = new List<ProjectDto>(page.Items.Count);
        foreach (var row in page.Items)
        {
            items.Add(await dtos.CreateAsync(row, ct));
        }

        return new PagedResult<ProjectDto>(items, page.Page, page.PageSize, page.TotalCount);
    }
}

public sealed record GetProjectQuery(Guid ProjectId) : IQuery<ProjectDto>;

public sealed class GetProjectHandler(
    IProjectAccess access,
    IProjectQueries queries,
    ProjectDtoFactory dtos) : IQueryHandler<GetProjectQuery, ProjectDto>
{
    public async Task<Result<ProjectDto>> HandleAsync(GetProjectQuery query, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var row = await queries.GetDetailsAsync(query.ProjectId, ct);
        return row is null ? Error.NotFound(ProjectErrors.NotFoundCode) : await dtos.CreateAsync(row, ct);
    }
}

public sealed record ListProjectStatusesQuery(Guid ProjectId) : IQuery<IReadOnlyList<ProjectStatusDto>>;

/// <summary>Statuses and their roles: for team leads only, who decide how each status counts.</summary>
public sealed class ListProjectStatusesHandler(
    IProjectAccess access,
    IProjectQueries queries) : IQueryHandler<ListProjectStatusesQuery, IReadOnlyList<ProjectStatusDto>>
{
    public async Task<Result<IReadOnlyList<ProjectStatusDto>>> HandleAsync(ListProjectStatusesQuery query, CancellationToken ct)
    {
        var teamLead = await access.RequireTeamLeadAsync(query.ProjectId, ct);
        if (teamLead.IsFailure)
        {
            return teamLead.Error!;
        }

        return Result.Success(await queries.ListStatusesAsync(query.ProjectId, ct));
    }
}

internal static class ProjectErrors
{
    public const string NotFoundCode = "project.not_found";
    public const string UnauthorizedCode = "auth.unauthorized";
}
