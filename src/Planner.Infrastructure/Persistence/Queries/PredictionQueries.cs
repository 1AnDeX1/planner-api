using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Predictions;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Read side of the forecasts: projections only, and only the user's own.</summary>
public sealed class PredictionQueries(AppDbContext db) : IPredictionQueries
{
    public async Task<PagedResult<ForecastListItemDto>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
    {
        // The author is in every query (rule 7 of the project): the user id comes from the token, never from the request.
        var own = db.Predictions.AsNoTracking().Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId);

        var total = await own.CountAsync(ct);
        var items = await own
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(p => new
            {
                p.Id,
                p.Title,
                p.CreatedAt,
                p.Revision,
                p.Status,
                p.P15Minutes,
                p.P50Minutes,
                p.P85Minutes,
                p.Confidence,
                p.RiskLevel,
                p.UserEstimateMinutes,
                p.LinkedExternalKey,
                p.ActualActiveMinutes,
            })
            .ToListAsync(ct);

        // The rule for "within the range" is the aggregate's own; the rows are projections, so it is applied here.
        return new PagedResult<ForecastListItemDto>(
            [
                .. items.Select(p => new ForecastListItemDto(
                    p.Id,
                    p.Title,
                    p.CreatedAt,
                    p.Revision,
                    p.Status,
                    p.P15Minutes,
                    p.P50Minutes,
                    p.P85Minutes,
                    p.Confidence,
                    p.RiskLevel,
                    p.UserEstimateMinutes,
                    p.LinkedExternalKey,
                    p.ActualActiveMinutes,
                    Prediction.IsWithinRange(p.Status, p.P15Minutes, p.P85Minutes, p.ActualActiveMinutes))),
            ],
            page,
            pageSize,
            total);
    }
}
