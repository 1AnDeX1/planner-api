using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Predictions;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Read side of the forecasts: projections only, and only the user's own.</summary>
public sealed class PredictionQueries : IPredictionQueries
{
    private readonly AppDbContext _db;

    public PredictionQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<PagedResult<ForecastListItemDto>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
    {
        // The author is in every query (rule 7 of the project): the user id comes from the token, never from the request.
        var own = _db.Predictions.AsNoTracking().Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId);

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
                p.ActualEffortMinutes,
                p.LinkedIssueId,
            })
            .ToListAsync(ct);

        // What the linked issues say about the fact (one more query for the page, not one per row).
        var linkedIds = items.Where(p => p.LinkedIssueId != null).Select(p => p.LinkedIssueId!.Value).Distinct().ToArray();
        var states = linkedIds.Length == 0
            ? []
            : await _db.Issues.AsNoTracking()
                .Where(i => linkedIds.Contains(i.Id))
                .Select(i => new { i.Id, State = new IssueActualState(i.IsDone, i.IsEligible, i.DeletedInTracker, i.TimeSpentMinutes) })
                .ToDictionaryAsync(i => i.Id, i => i.State, ct);

        // The rule for "within the range" is the aggregate's own; the rows are projections, so it is applied here.
        return new PagedResult<ForecastListItemDto>(
            [
                .. items.Select(p =>
                {
                    var (status, reason) = ActualAvailability.Evaluate(
                        p.LinkedExternalKey is not null,
                        p.ActualEffortMinutes is not null,
                        p.LinkedIssueId is { } id ? states.GetValueOrDefault(id) : null);

                    return new ForecastListItemDto(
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
                        p.ActualEffortMinutes,
                        status,
                        reason,
                        Prediction.IsWithinRange(p.Status, p.P15Minutes, p.P85Minutes, p.ActualEffortMinutes));
                }),
            ],
            page,
            pageSize,
            total);
    }
}
