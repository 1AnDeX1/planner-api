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
    Task<HistorySnapshot> GetAsync(Guid projectId, CancellationToken ct) => GetAsync(projectId, FeatureVariant.Creation, ct);

    /// <summary>
    /// The same history with the features of <paramref name="variant"/> (plan 20). For <see cref="FeatureVariant.Final"/> every usable issue
    /// has its final features of the current version before the history is read (missing ones are built from the stored fields of the
    /// issue, without the tracker), so the history of the final variant is never partial.
    /// </summary>
    Task<HistorySnapshot> GetAsync(Guid projectId, FeatureVariant variant, CancellationToken ct);
}
