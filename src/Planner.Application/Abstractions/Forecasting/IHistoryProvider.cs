using Planner.Domain.Forecasting.Model;

namespace Planner.Application.Abstractions.Forecasting;

/// <summary>Supplies the history a forecast is made from.</summary>
public interface IHistoryProvider
{
    /// <summary>
    /// The usable issues of the project (eligible, not deleted in the tracker) of its <b>current</b> <c>index_version</c>, by completion
    /// time. The object is immutable and shared between requests: never change it. Throws when the project does not exist (callers have
    /// checked access already).
    /// </summary>
    Task<HistorySnapshot> GetAsync(Guid projectId, CancellationToken ct);
}
