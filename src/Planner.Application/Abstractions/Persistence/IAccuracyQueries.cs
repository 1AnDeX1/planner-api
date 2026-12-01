using Planner.Application.Features.Analytics;
using Planner.Domain.Forecasting.Model;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>The estimates of the issues one person worked on: how many, the median of actual/estimate, how many were within the factor.</summary>
public sealed record EstimateSample(int IssueCount, double? MedianActualToEstimate, int WithinFactorCount, int OverrunCount);

/// <summary>The forecasts of one author that have a known actual time.</summary>
public sealed record ForecastSample(int Count, int WithinRangeCount, double? MedianActualToP50, int UnavailableCount = 0);

/// <summary>
/// One group of the trust page, with the raw counts. The use case hides the group when too few authors stand behind it; these counts
/// never leave the application for a hidden group.
/// </summary>
public sealed record TrustGroupRow(string? Month, int ForecastCount, int AuthorCount, int WithinRangeCount, double? MedianActualToP50);

/// <summary>One group of the team analytics, with the raw counts. The use case hides it when too few people stand behind it.</summary>
public sealed record EstimationGroupRow(string Value, int IssueCount, int PersonCount, double? MedianActualToEstimate, int WithinFactorCount, int OverrunCount);

public enum EstimationGrouping
{
    Type,
    Component,
}

/// <summary>A forecast (status ok) with a known actual time. The author is only there to count different authors.</summary>
public sealed record ResolvedForecast(
    DateTimeOffset CreatedAt,
    Guid? AuthorId,
    string? IssueType,
    int P15Minutes,
    int P50Minutes,
    int P85Minutes,
    int ActualMinutes);

/// <summary>A usable issue with a snapshot: its type there, its target time, and the person (only there to count different people).</summary>
public sealed record IssueTime(string IssueType, int TargetMinutes, Guid? PersonId);

/// <summary>What became of a forecast. The author is only there to count different authors.</summary>
public sealed record ForecastOutcome(string? IssueType, Guid? AuthorId, ForecastStatus Status, AbstainReason? Reason);

/// <summary>
/// The numbers behind the profile of accuracy, "can I trust it" and the team analytics (docs/DATABASE.md, section 6, queries 5, 6 and 8).
/// The profile queries take the user as an argument that only the use case fills, from the token (never from the request): the user
/// is a predicate of the SQL itself.
/// </summary>
public interface IAccuracyQueries
{
    /// <summary>Whether the user has confirmed a tracker account on the connection of the project.</summary>
    Task<bool> HasTrackerLinkAsync(Guid projectId, Guid currentUserId, CancellationToken ct);

    /// <summary>The usable issues of the project whose primary person is the account of <paramref name="currentUserId"/> and that have an estimate.</summary>
    Task<EstimateSample> GetOwnEstimatesAsync(Guid projectId, Guid currentUserId, decimal factor, CancellationToken ct);

    /// <summary>The forecasts of the project made by <paramref name="currentUserId"/> (status ok) with a known actual time.</summary>
    Task<ForecastSample> GetOwnForecastsAsync(Guid projectId, Guid currentUserId, CancellationToken ct);

    /// <summary>
    /// Forecasts of the project (status ok, known actual time, made in [from, to]) by calendar month in UTC (months without forecasts are
    /// left out), and the whole window as the row with a null month (always present, possibly with zero forecasts).
    /// <b>The row of the whole window is computed over the months that have at least <paramref name="minAuthors"/> different authors
    /// only</b>: the forecasts of a month that will be hidden are not in it, so that "whole window minus shown months" says nothing about them.
    /// </summary>
    Task<IReadOnlyList<TrustGroupRow>> GetTrustGroupsAsync(Guid projectId, DateTimeOffset from, DateTimeOffset to, int minAuthors, CancellationToken ct);

    /// <summary>Usable, not deleted issues with an estimate, grouped by type or by component (an issue counts in each of its components).</summary>
    Task<IReadOnlyList<EstimationGroupRow>> GetEstimationGroupsAsync(Guid projectId, EstimationGrouping grouping, decimal factor, CancellationToken ct);

    /// <summary>All the usable issues with an estimate and a logged time as one row (the team level); <c>Value</c> is empty.</summary>
    Task<EstimationGroupRow> GetTeamEstimatesAsync(Guid projectId, decimal factor, CancellationToken ct);

    /// <summary>The forecasts of <see cref="GetOwnForecastsAsync"/> one by one, the oldest first.</summary>
    Task<IReadOnlyList<AccuracyPointDto>> GetOwnForecastPointsAsync(Guid projectId, Guid currentUserId, CancellationToken ct);

    /// <summary>Every forecast of the project (status ok) with a known actual time, whenever it was made.</summary>
    Task<IReadOnlyList<ResolvedForecast>> GetResolvedForecastsAsync(Guid projectId, CancellationToken ct);

    /// <summary>The usable, not deleted issues of the project that have a snapshot.</summary>
    Task<IReadOnlyList<IssueTime>> GetIssueTimesAsync(Guid projectId, CancellationToken ct);

    /// <summary>Every forecast of the project: its type, its author and whether (why) it was refused.</summary>
    Task<IReadOnlyList<ForecastOutcome>> GetForecastOutcomesAsync(Guid projectId, CancellationToken ct);

    /// <summary>How many different primary persons the given issues of the project have (issues without one add nobody).</summary>
    Task<int> CountPrimaryPersonsAsync(Guid projectId, IReadOnlyCollection<Guid> issueIds, CancellationToken ct);
}
