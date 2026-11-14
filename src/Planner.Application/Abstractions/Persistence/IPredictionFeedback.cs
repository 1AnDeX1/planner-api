namespace Planner.Application.Abstractions.Persistence;

/// <summary>How many forecasts one refresh touched. Only numbers: this is what the sync logs.</summary>
/// <param name="Linked">Forecasts that learned the imported issue behind their key.</param>
/// <param name="Filled">Forecasts whose actual time was set or changed.</param>
/// <param name="Cleared">Forecasts whose actual time was taken back.</param>
public sealed record ActualsRefreshResult(int Linked, int Filled, int Cleared)
{
    public int Total => Linked + Filled + Cleared;
}

/// <summary>
/// Closes the loop "forecast → reality" (plan 10, 10.3). Called by the sync run in the transaction that ends the run; it is done by
/// the system, not by a user, so it leaves nothing in the audit log.
/// </summary>
public interface IPredictionFeedback
{
    /// <summary>
    /// For the forecasts of the project that are linked to an issue key: (1) link the imported issue with that key; (2) set the actual
    /// time of the ones whose issue is completed, usable and not deleted in the tracker, when it differs from what is stored; (3) take
    /// the actual time back where the issue is no longer such an issue (reopened, unusable, deleted). Runs in the current transaction.
    /// </summary>
    Task<ActualsRefreshResult> RefreshActualsAsync(Guid projectId, DateTimeOffset now, CancellationToken ct);
}
