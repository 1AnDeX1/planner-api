using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Forecasting.Model;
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

    public async Task<IReadOnlyList<LinkedForecastRow>> ListOwnLinkedAsync(Guid projectId, Guid userId, CancellationToken ct)
    {
        var rows = await Own(projectId, userId)
            .Where(p => p.LinkedExternalKey != null)
            .Select(p => new { p.Status, p.P15Minutes, p.P85Minutes, p.ActualEffortMinutes, p.LinkedIssueId })
            .ToListAsync(ct);

        var states = await LinkedStatesAsync(rows.Select(p => p.LinkedIssueId), ct);

        return
        [
            .. rows.Select(p => new LinkedForecastRow(
                p.Status,
                p.P15Minutes,
                p.P85Minutes,
                p.ActualEffortMinutes,
                ActualAvailability.Evaluate(
                    true,
                    p.ActualEffortMinutes is not null,
                    p.LinkedIssueId is { } id ? states.GetValueOrDefault(id) : null).Status)),
        ];
    }

    public async Task<IReadOnlyList<ForecastExportRow>> ListForExportAsync(
        Guid projectId, Guid userId, ForecastExportCriteria criteria, CancellationToken ct)
    {
        var query = Own(projectId, userId);
        query = criteria.Filter switch
        {
            ForecastListFilter.WithFact => query.Where(p => p.LinkedExternalKey != null && p.ActualEffortMinutes != null),
            ForecastListFilter.Unlinked => query.Where(p => p.LinkedExternalKey == null),
            ForecastListFilter.Abstained => query.Where(p => p.Status == ForecastStatus.Abstained),
            _ => query,
        };

        if (criteria.Search is { } search)
        {
            var pattern = "%" + IssueQueries.EscapeLikePattern(search) + "%";
            query = query.Where(p => EF.Functions.ILike(p.Title, pattern, "\\")
                                     || (p.LinkedExternalKey != null && EF.Functions.ILike(p.LinkedExternalKey, pattern, "\\")));
        }

        if (criteria.From is { } from)
        {
            query = query.Where(p => p.CreatedAt >= from);
        }

        if (criteria.To is { } to)
        {
            query = query.Where(p => p.CreatedAt < to);
        }

        var rows = await query
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .Select(p => new
            {
                p.CreatedAt,
                p.Title,
                p.IssueType,
                p.LinkedExternalKey,
                p.Status,
                p.AbstainReason,
                p.P15Minutes,
                p.P50Minutes,
                p.P85Minutes,
                p.UserEstimateMinutes,
                p.ActualEffortMinutes,
                p.LinkedIssueId,
            })
            .ToListAsync(ct);

        var states = await LinkedStatesAsync(rows.Select(p => p.LinkedIssueId), ct);

        return
        [
            .. rows.Select(p => new ForecastExportRow(
                p.CreatedAt,
                p.Title,
                p.IssueType,
                p.LinkedExternalKey,
                p.Status,
                p.AbstainReason,
                p.P15Minutes,
                p.P50Minutes,
                p.P85Minutes,
                p.UserEstimateMinutes,
                p.ActualEffortMinutes,
                ActualAvailability.Evaluate(
                    p.LinkedExternalKey is not null,
                    p.ActualEffortMinutes is not null,
                    p.LinkedIssueId is { } id ? states.GetValueOrDefault(id) : null).Status)),
        ];
    }

    public async Task<PagedResult<ForecastListItemDto>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var own = Own(projectId, userId);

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

        var states = await LinkedStatesAsync(items.Select(p => p.LinkedIssueId), ct);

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

    // The author is in every query (rule 7 of the project): the user id comes from the token, never from the request.
    private IQueryable<Prediction> Own(Guid projectId, Guid userId)
        => _db.Predictions.AsNoTracking().Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId);

    // What the linked issues say about the fact: one query for all the rows, not one per row.
    private async Task<Dictionary<Guid, IssueActualState>> LinkedStatesAsync(IEnumerable<Guid?> linkedIssueIds, CancellationToken ct)
    {
        var ids = linkedIssueIds.Where(id => id != null).Select(id => id!.Value).Distinct().ToArray();
        return ids.Length == 0
            ? []
            : await _db.Issues.AsNoTracking()
                .Where(i => ids.Contains(i.Id))
                .Select(i => new { i.Id, State = new IssueActualState(i.IsDone, i.IsEligible, i.DeletedInTracker, i.TimeSpentMinutes) })
                .ToDictionaryAsync(i => i.Id, i => i.State, ct);
    }
}
