namespace Planner.Domain.Issues;

/// <summary>The story points an issue had when work on it started.</summary>
public static class StoryPointsResolver
{
    /// <summary>
    /// The value of the last change at or before <paramref name="firstInWorkStart"/>; the value at creation when there is no such
    /// change or work never started. A change to "no value" counts: the points were cleared before the work began.
    /// </summary>
    public static decimal? AtWorkStart(
        decimal? atCreation,
        IReadOnlyList<(DateTimeOffset At, decimal? Value)> changes,
        DateTimeOffset? firstInWorkStart)
    {
        ArgumentNullException.ThrowIfNull(changes);

        if (firstInWorkStart is not { } start)
        {
            return atCreation;
        }

        // OrderBy is stable: of several changes at the same moment the one that came later in the input wins.
        var result = atCreation;
        foreach (var change in changes.Where(change => change.At <= start).OrderBy(change => change.At))
        {
            result = change.Value;
        }

        return result;
    }
}
