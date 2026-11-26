using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Issues;

public sealed record FacetValueDto(string Value, int Count);

/// <summary>The values of the forecast form (issue type, components, labels) with the number of eligible issues that have them.</summary>
public sealed record FacetsDto(
    IReadOnlyList<FacetValueDto> IssueTypes,
    IReadOnlyList<FacetValueDto> Components,
    IReadOnlyList<FacetValueDto> Labels);

public sealed record GetFacetsQuery(Guid ProjectId) : IQuery<FacetsDto>;

/// <summary>Facets of the project, for any member: they feed the forecast form.</summary>
public sealed class GetFacetsHandler : IQueryHandler<GetFacetsQuery, FacetsDto>
{
    /// <summary>The most frequent labels returned; a project may have thousands.</summary>
    public const int MaxLabels = 100;

    private readonly IProjectAccess _access;
    private readonly IFacetsQueries _queries;

    public GetFacetsHandler(IProjectAccess access, IFacetsQueries queries)
    {
        _access = access;
        _queries = queries;
    }

    public async Task<Result<FacetsDto>> HandleAsync(GetFacetsQuery query, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(query.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        return await _queries.GetAsync(query.ProjectId, MaxLabels, ct);
    }
}
