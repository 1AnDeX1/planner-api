using Planner.Domain.Predictions;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>A forecast linked to an issue key, as far as reusing it is concerned.</summary>
public sealed record LinkedForecastRef(Guid Id, int? ActualEffortMinutes);

public interface IPredictionRepository
{
    /// <summary>
    /// The forecast of this project made by this user, with its analogs, or null (also when it belongs to somebody else: the
    /// filter is part of the query). <paramref name="track"/> is false for reading only.
    /// </summary>
    Task<Prediction?> GetOwnedAsync(Guid projectId, Guid predictionId, Guid userId, bool track, CancellationToken ct);

    /// <summary>
    /// The forecasts of this user in the project that are linked to the issue key (upper case), newest first; the user is part of the query.
    /// </summary>
    Task<IReadOnlyList<LinkedForecastRef>> ListOwnedLinkedAsync(Guid projectId, Guid userId, string issueKey, CancellationToken ct);

    void Add(Prediction prediction);

    /// <summary>
    /// Saves the analogs a recalculation put into the (tracked) forecast in place of the old ones: deletes the stored rows and inserts the
    /// new ones in the current transaction. Not left to the change tracker, which could not tell a replaced row from an unchanged one
    /// when old and new rows share a key.
    /// </summary>
    Task ReplaceAnalogsAsync(Guid predictionId, IReadOnlyCollection<PredictionAnalog> analogs, CancellationToken ct);
}
