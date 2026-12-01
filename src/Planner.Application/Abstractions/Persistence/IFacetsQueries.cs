using Planner.Application.Features.Issues;

namespace Planner.Application.Abstractions.Persistence;

public interface IFacetsQueries
{
    /// <summary>The values to offer in the forecast form, counted over the eligible issues that are not deleted in the tracker.</summary>
    Task<FacetsDto> GetAsync(Guid projectId, int maxLabels, CancellationToken ct);

    /// <summary>The types of <see cref="GetAsync"/> alone, the most frequent first: the database counts them, nothing else is read.</summary>
    Task<IReadOnlyList<FacetValueDto>> GetTypesAsync(Guid projectId, CancellationToken ct);
}
