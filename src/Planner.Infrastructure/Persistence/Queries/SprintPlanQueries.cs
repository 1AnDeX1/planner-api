using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Domain.Sprints;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>Read side of the sprint plans: projections only, and only the user's own.</summary>
public sealed class SprintPlanQueries : ISprintPlanQueries
{
    private readonly AppDbContext _db;

    public SprintPlanQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<SprintCandidate>> ListCandidatesAsync(
        Guid projectId,
        Guid userId,
        IReadOnlyCollection<Guid> forecastIds,
        CancellationToken ct)
    {
        var ids = forecastIds.ToArray();

        // The author is in the query (rule 7 of the project). Only the columns a plan needs: never the text or the analogs of a forecast.
        return await _db.Predictions.AsNoTracking()
            .Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId && ids.Contains(p.Id))
            .Select(p => new SprintCandidate(
                p.Id,
                p.ProjectId,
                p.CreatedByUserId,
                p.Status,
                p.AbstainReason,
                p.SampleMinutes,
                p.UserEstimateMinutes,
                p.Confidence))
            .ToListAsync(ct);
    }

    public async Task<PagedResult<SprintPlanSummary>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var own = _db.SprintPlans.AsNoTracking().Where(p => p.ProjectId == projectId && p.OwnerUserId == userId);

        var total = await own.CountAsync(ct);
        var plans = await own
            .Include(p => p.Items)
            .OrderByDescending(p => p.UpdatedAt)
            .ThenByDescending(p => p.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<SprintPlanSummary>(
            [
                .. plans.Select(p => new SprintPlanSummary(
                    p.Id,
                    p.Name,
                    p.CapacityMinutes,
                    p.Confidence,
                    p.ForecastIds,
                    p.InputHash,
                    p.Result,
                    p.ComputedAt,
                    p.UpdatedAt)),
            ],
            page,
            pageSize,
            total);
    }
}
