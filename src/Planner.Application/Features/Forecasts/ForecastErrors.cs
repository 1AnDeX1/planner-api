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

    /// <summary>An issue cannot be created from a refusal: there is no range to compare its time with.</summary>
    public const string RefusedCode = "forecast.refused";

    /// <summary>The forecast has an issue already; creating another one would leave one of them without a forecast.</summary>
    public const string AlreadyLinkedCode = "forecast.already_linked";

    /// <summary>A creation for this forecast is running; this request did not reach the tracker.</summary>
    public const string CreationInProgressCode = "forecast.creation_in_progress";

    /// <summary>The issue was created in the tracker and the forecast could not be linked to it; the response names the key.</summary>
    public const string IssueCreatedNotLinkedCode = "forecast.issue_created_not_linked";
}
