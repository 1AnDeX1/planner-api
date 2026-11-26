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
public sealed class ListProjectsHandler : IQueryHandler<ListProjectsQuery, PagedResult<ProjectDto>>
{
    private readonly ICurrentUser _currentUser;
    private readonly IProjectQueries _queries;
    private readonly ProjectDtoFactory _dtos;

    public ListProjectsHandler(ICurrentUser currentUser, IProjectQueries queries, ProjectDtoFactory dtos)
    {
        _currentUser = currentUser;
        _queries = queries;
        _dtos = dtos;
    }

    public async Task<Result<PagedResult<ProjectDto>>> HandleAsync(ListProjectsQuery query, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
        {
            return Error.Unauthorized(ProjectErrors.UnauthorizedCode);
        }

        var page = await _queries.ListForUserAsync(userId, query.Page, query.PageSize, ct);

        var items = new List<ProjectDto>(page.Items.Count);
        foreach (var row in page.Items)
        {
            items.Add(await _dtos.CreateAsync(row, ct));
        }

        return new PagedResult<ProjectDto>(items, page.Page, page.PageSize, page.TotalCount);
    }
}

public sealed record GetProjectQuery(Guid ProjectId) : IQuery<ProjectDto>;

public sealed class GetProjectHandler : IQueryHandler<GetProjectQuery, ProjectDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _queries;
    private readonly ProjectDtoFactory _dtos;

    public GetProjectHandler(IProjectAccess access, IProjectQueries queries, ProjectDtoFactory dtos)
    {
        _access = access;
        _queries = queries;
        _dtos = dtos;
    }

    public async Task<Result<ProjectDto>> HandleAsync(GetProjectQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var row = await _queries.GetDetailsAsync(query.ProjectId, ct);
        return row is null ? Error.NotFound(ProjectErrors.NotFoundCode) : await _dtos.CreateAsync(row, ct);
    }
}

internal static class ProjectErrors
{
    public const string NotFoundCode = "project.not_found";
    public const string UnauthorizedCode = "auth.unauthorized";
}
