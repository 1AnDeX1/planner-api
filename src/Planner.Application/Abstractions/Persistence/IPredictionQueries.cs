using Planner.Application.Common;
using Planner.Application.Features.Forecasts;

namespace Planner.Application.Abstractions.Persistence;

public interface IPredictionQueries
{
    /// <summary>The forecasts the user made in the project, newest first. The user id always comes from the token.</summary>
    Task<PagedResult<ForecastListItemDto>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct);
}
