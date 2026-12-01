using Planner.Application.Common;
using Planner.Domain.Sprints;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>A stored plan as far as the list shows it.</summary>
public sealed record SprintPlanSummary(
    Guid Id,
    string Name,
    int CapacityMinutes,
    double Confidence,
    IReadOnlyList<Guid> ForecastIds,
    string InputHash,
    SprintPlanResult Result,
    DateTimeOffset ComputedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Read side of the sprint plans. Every query is limited to the user it is given (plans and forecasts are private).</summary>
public interface ISprintPlanQueries
{
    /// <summary>
    /// The forecasts among <paramref name="forecastIds"/> that belong to this user in this project, in no particular order; the others are
    /// left out without a word. One query, whatever the number of ids.
    /// </summary>
    Task<IReadOnlyList<SprintCandidate>> ListCandidatesAsync(Guid projectId, Guid userId, IReadOnlyCollection<Guid> forecastIds, CancellationToken ct);

    /// <summary>The user's own plans in the project, the most recently changed first.</summary>
    Task<PagedResult<SprintPlanSummary>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct);
}
