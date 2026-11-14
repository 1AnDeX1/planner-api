namespace Planner.Application.Features.Forecasts;

/// <summary>Error codes of the forecast use cases (docs/error-codes.md).</summary>
public static class ForecastErrors
{
    /// <summary>No such forecast, or it was made by someone else (deliberately the same answer).</summary>
    public const string NotFoundCode = "forecast.not_found";

    /// <summary>The forecast was recalculated by another request after this one read it.</summary>
    public const string ConcurrentUpdateCode = "forecast.concurrent_update";

    /// <summary>The forecast already has the actual time of its issue: it can no longer be linked to another issue or unlinked.</summary>
    public const string AlreadyResolvedCode = "forecast.already_resolved";
}
