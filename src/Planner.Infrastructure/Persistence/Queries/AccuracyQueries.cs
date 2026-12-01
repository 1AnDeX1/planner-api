using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Analytics;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>An eligible issue with an estimate and a worklog: the logged time, the estimate, the assignee at completion.</summary>
internal sealed record EstimatedIssueRow(int? EffortMinutes, int EstimateMinutes, Guid? PersonId);

/// <summary>An eligible issue with an estimate and its grouping values (the type, the components) from the snapshot.</summary>
internal sealed record EstimatedIssueTypeRow(string IssueType, int? EffortMinutes, int EstimateMinutes, Guid? PersonId);

internal sealed record EstimatedIssueComponentsRow(IReadOnlyList<string> Components, int? EffortMinutes, int EstimateMinutes, Guid? PersonId);

/// <summary>A forecast that has a known actual time (from the worklog).</summary>
internal sealed record ResolvedForecastRow(
    DateTimeOffset CreatedAt,
    Guid? CreatedByUserId,
    int? ActualMinutes,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes);

/// <summary>
/// The numbers behind the profile of accuracy, "can I trust it" and the team analytics (docs/DATABASE.md, section 6, queries 5, 6, 8).
/// The rows are filtered and projected by the database; the groups, the counts and the median are made here, because LINQ has no
/// percentile and the lists of components cannot be unnested through the converter. The profile queries have the user as a predicate
/// (<c>PrimaryPersonId</c> of a linked person / <c>CreatedByUserId</c>), with nothing to leave it out.
/// </summary>
public sealed class AccuracyQueries : IAccuracyQueries
{
    private readonly AppDbContext _db;

    public AccuracyQueries(AppDbContext db)
    {
        _db = db;
    }

    public Task<bool> HasTrackerLinkAsync(Guid projectId, Guid currentUserId, CancellationToken ct)
        => _db.TrackerPeople.AsNoTracking().AnyAsync(
            person => person.LinkedUserId == currentUserId
                      && _db.Projects.Any(project => project.Id == projectId && project.ConnectionId == person.ConnectionId),
            ct);

    public async Task<EstimateSample> GetOwnEstimatesAsync(Guid projectId, Guid currentUserId, decimal factor, CancellationToken ct)
    {
        var rows = await EstimatedIssues(projectId)
            .Where(i => _db.TrackerPeople.Any(person => person.Id == i.PrimaryPersonId && person.LinkedUserId == currentUserId))
            .Select(i => new EstimatedIssueRow(i.TimeSpentMinutes, i.OriginalEstimateMinutes!.Value, i.PrimaryPersonId))
            .ToListAsync(ct);

        var sample = AccuracyMath.Summarise(rows, factor);
        return new EstimateSample(sample.IssueCount, sample.MedianRatio, sample.WithinCount, sample.OverrunCount);
    }

    public async Task<ForecastSample> GetOwnForecastsAsync(Guid projectId, Guid currentUserId, CancellationToken ct)
    {
        var rows = await ResolvedForecasts(projectId)
            .Where(p => p.CreatedByUserId == currentUserId)
            .Select(p => new ResolvedForecastRow(p.CreatedAt, p.CreatedByUserId, p.ActualEffortMinutes, p.P15Minutes, p.P50Minutes, p.P85Minutes))
            .ToListAsync(ct);

        var sample = AccuracyMath.Summarise(rows);
        // Own forecasts linked to a completed issue that gives no fact: no worklog, or not usable (deleted, excluded, too little time).
        var unavailable = await _db.Predictions.AsNoTracking()
            .Where(p => p.ProjectId == projectId && p.CreatedByUserId == currentUserId && p.LinkedIssueId != null && p.ActualEffortMinutes == null)
            .CountAsync(p => _db.Issues.Any(i => i.Id == p.LinkedIssueId && i.IsDone
                && (i.DeletedInTracker || !i.IsEligible || i.TargetSource != TargetSource.Worklog)), ct);

        return new ForecastSample(sample.ForecastCount, sample.WithinCount, sample.MedianRatio, unavailable);
    }

    public async Task<IReadOnlyList<TrustGroupRow>> GetTrustGroupsAsync(
        Guid projectId, DateTimeOffset from, DateTimeOffset to, int minAuthors, CancellationToken ct)
    {
        var start = from.ToUniversalTime();
        var end = to.ToUniversalTime();

        var forecasts = await ResolvedForecasts(projectId)
            .Where(p => p.CreatedAt >= start && p.CreatedAt <= end)
            .Select(p => new ResolvedForecastRow(p.CreatedAt, p.CreatedByUserId, p.ActualEffortMinutes, p.P15Minutes, p.P50Minutes, p.P85Minutes))
            .ToListAsync(ct);

        // One row per calendar month in UTC (all of them: the use case hides the small ones), and one row, with a null month, for the
        // whole window computed over the forecasts of the months that have enough authors only (a month that will be hidden is not in it).
        var months = forecasts
            .GroupBy(forecast => forecast.CreatedAt.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture), StringComparer.Ordinal)
            .OrderBy(month => month.Key, StringComparer.Ordinal)
            .ToList();

        var rows = new List<TrustGroupRow>(months.Count + 1);
        foreach (var month in months)
        {
            rows.Add(ToTrustRow(month.Key, AccuracyMath.Summarise(month.ToList())));
        }

        var shown = months
            .Where(month => AccuracyMath.CountAuthors(month) >= minAuthors)
            .SelectMany(month => month)
            .ToList();
        rows.Add(ToTrustRow(null, AccuracyMath.Summarise(shown)));

        return rows;
    }

    public async Task<IReadOnlyList<EstimationGroupRow>> GetEstimationGroupsAsync(
        Guid projectId, EstimationGrouping grouping, decimal factor, CancellationToken ct)
    {
        var groups = new Dictionary<string, List<EstimatedIssueRow>>(StringComparer.Ordinal);

        if (grouping == EstimationGrouping.Type)
        {
            var rows = await EstimatedIssues(projectId)
                .Where(i => i.Features != null)
                .Select(i => new EstimatedIssueTypeRow(i.Features!.IssueType, i.TimeSpentMinutes, i.OriginalEstimateMinutes!.Value, i.PrimaryPersonId))
                .ToListAsync(ct);

            foreach (var row in rows)
            {
                Add(groups, row.IssueType, new EstimatedIssueRow(row.EffortMinutes, row.EstimateMinutes, row.PersonId));
            }
        }
        else
        {
            var rows = await EstimatedIssues(projectId)
                .Where(i => i.Features != null)
                .Select(i => new EstimatedIssueComponentsRow(i.Features!.Components, i.TimeSpentMinutes, i.OriginalEstimateMinutes!.Value, i.PrimaryPersonId))
                .ToListAsync(ct);

            // An issue counts in each of its components (once for every time the component is listed).
            foreach (var row in rows)
            {
                foreach (var component in row.Components)
                {
                    Add(groups, component, new EstimatedIssueRow(row.EffortMinutes, row.EstimateMinutes, row.PersonId));
                }
            }
        }

        return [.. groups.Select(group =>
        {
            var sample = AccuracyMath.Summarise(group.Value, factor);
            return new EstimationGroupRow(group.Key, sample.IssueCount, sample.PersonCount, sample.MedianRatio, sample.WithinCount, sample.OverrunCount);
        })];
    }

    public async Task<EstimationGroupRow> GetTeamEstimatesAsync(Guid projectId, decimal factor, CancellationToken ct)
    {
        var rows = await EstimatedIssues(projectId)
            .Select(i => new EstimatedIssueRow(i.TimeSpentMinutes, i.OriginalEstimateMinutes!.Value, i.PrimaryPersonId))
            .ToListAsync(ct);

        var sample = AccuracyMath.Summarise(rows, factor);
        return new EstimationGroupRow(string.Empty, sample.IssueCount, sample.PersonCount, sample.MedianRatio, sample.WithinCount, sample.OverrunCount);
    }

    public async Task<IReadOnlyList<AccuracyPointDto>> GetOwnForecastPointsAsync(Guid projectId, Guid currentUserId, CancellationToken ct)
        => await ResolvedForecasts(projectId)
            .Where(p => p.CreatedByUserId == currentUserId)
            .OrderBy(p => p.CreatedAt)
            .ThenBy(p => p.Id)
            .Select(p => new AccuracyPointDto(p.P15Minutes!.Value, p.P50Minutes!.Value, p.P85Minutes!.Value, p.ActualEffortMinutes!.Value))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ResolvedForecast>> GetResolvedForecastsAsync(Guid projectId, CancellationToken ct)
        => await ResolvedForecasts(projectId)
            .Select(p => new ResolvedForecast(
                p.CreatedAt,
                p.CreatedByUserId,
                p.IssueType,
                p.P15Minutes!.Value,
                p.P50Minutes!.Value,
                p.P85Minutes!.Value,
                p.ActualEffortMinutes!.Value))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<IssueTime>> GetIssueTimesAsync(Guid projectId, CancellationToken ct)
        => await _db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker && i.Features != null)
            .Select(i => new IssueTime(i.Features!.IssueType, i.TargetMinutes!.Value, i.PrimaryPersonId))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ForecastOutcome>> GetForecastOutcomesAsync(Guid projectId, CancellationToken ct)
        => await _db.Predictions.AsNoTracking()
            .Where(p => p.ProjectId == projectId)
            .Select(p => new ForecastOutcome(p.IssueType, p.CreatedByUserId, p.Status, p.AbstainReason))
            .ToListAsync(ct);

    public Task<int> CountPrimaryPersonsAsync(Guid projectId, IReadOnlyCollection<Guid> issueIds, CancellationToken ct)
    {
        var ids = issueIds.ToArray();
        return _db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == projectId && ids.Contains(i.Id) && i.PrimaryPersonId != null)
            .Select(i => i.PrimaryPersonId)
            .Distinct()
            .CountAsync(ct);
    }

    private static void Add(Dictionary<string, List<EstimatedIssueRow>> groups, string value, EstimatedIssueRow row)
    {
        if (!groups.TryGetValue(value, out var list))
        {
            list = [];
            groups[value] = list;
        }

        list.Add(row);
    }

    private static TrustGroupRow ToTrustRow(string? month, ForecastSummary sample)
        => new(month, sample.ForecastCount, sample.AuthorCount, sample.WithinCount, sample.MedianRatio);

    // The usable issues of the project that have an estimate and whose target time is the logged time: for an issue with an estimate only the ratio actual / estimate would be 1 by construction.
    private IQueryable<Issue> EstimatedIssues(Guid projectId)
        => _db.Issues.AsNoTracking()
            .Where(i => i.ProjectId == projectId && i.IsEligible && !i.DeletedInTracker && i.OriginalEstimateMinutes > 0
                        && i.TargetSource == TargetSource.Worklog);

    // The forecasts of the project with an answer and a known actual time.
    private IQueryable<Prediction> ResolvedForecasts(Guid projectId)
        => _db.Predictions.AsNoTracking()
            .Where(p => p.ProjectId == projectId && p.Status == ForecastStatus.Ok && p.ActualEffortMinutes != null);
}
