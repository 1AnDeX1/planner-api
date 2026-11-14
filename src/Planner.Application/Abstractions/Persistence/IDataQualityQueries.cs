using Planner.Application.Features.Issues;

namespace Planner.Application.Abstractions.Persistence;

public interface IDataQualityQueries
{
    /// <summary>The numbers of the data quality report (docs/DATABASE.md, section 6, query 4). Groups with fewer than <see cref="DataQualityData.LowDataBelow"/> eligible issues are marked.</summary>
    Task<DataQualityData> GetAsync(Guid projectId, CancellationToken ct);
}
