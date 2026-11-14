namespace Planner.Application.Common;

/// <summary>Error codes that more than one layer needs to know.</summary>
public static class CommonErrors
{
    /// <summary>The same aggregate was changed by someone else after it was read (the optimistic concurrency token did not match).</summary>
    public const string ConcurrencyConflictCode = "common.concurrency_conflict";
}
