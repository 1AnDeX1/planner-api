using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Forecasting.Model;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>The views of "my forecasts".</summary>
public enum ForecastListFilter
{
    All,

    /// <summary>Linked to an issue and the actual time is known.</summary>
    WithFact,

    /// <summary>Not linked to any issue.</summary>
    Unlinked,

    /// <summary>Refusals.</summary>
    Abstained,
}

/// <summary>
/// Which of the user's forecasts are exported: a view, a text looked for in the title and in the linked key whatever the case, and the
/// moments of creation from <paramref name="From"/> (included) to <paramref name="To"/> (excluded). A null bound or text does not narrow.
/// </summary>
public sealed record ForecastExportCriteria(ForecastListFilter Filter, string? Search, DateTimeOffset? From, DateTimeOffset? To);

/// <summary>One forecast as the export needs it.</summary>
public sealed record ForecastExportRow(
    DateTimeOffset CreatedAt,
    string Title,
    string? IssueType,
    string? LinkedExternalKey,
    ForecastStatus Status,
    AbstainReason? AbstainReason,
    int? P15Minutes,
    int? P50Minutes,
    int? P85Minutes,
    int? UserEstimateMinutes,
    int? ActualEffortMinutes,
    ActualStatus ActualStatus);

/// <summary>A forecast that is linked to an issue, as far as counting its outcome needs it.</summary>
public sealed record LinkedForecastRow(
    ForecastStatus Status,
    int? P15Minutes,
    int? P85Minutes,
    int? ActualEffortMinutes,
    ActualStatus ActualStatus);

public interface IPredictionQueries
{
    /// <summary>The user's own forecasts in the project that are linked to an issue, in no particular order.</summary>
    Task<IReadOnlyList<LinkedForecastRow>> ListOwnLinkedAsync(Guid projectId, Guid userId, CancellationToken ct);

    /// <summary>The forecasts the user made in the project, newest first. The user id always comes from the token.</summary>
    Task<PagedResult<ForecastListItemDto>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct);

    /// <summary>All the forecasts of <see cref="ListAsync"/> that meet the criteria, in the same order.</summary>
    Task<IReadOnlyList<ForecastExportRow>> ListForExportAsync(Guid projectId, Guid userId, ForecastExportCriteria criteria, CancellationToken ct);
}
