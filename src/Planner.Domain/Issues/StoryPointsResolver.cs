namespace Planner.Domain.Issues;

/// <summary>Where the story points of the snapshot of an issue come from; the database spelling is snake_case.</summary>
public enum StoryPointsOrigin
{
    /// <summary>No value is known (never set, or the history could not be read).</summary>
    None,

    /// <summary>The value the issue had at creation, rebuilt from the change history.</summary>
    Creation,

    /// <summary>Empty at creation; the first value that was ever set afterwards. It arrived after the creation: chronological checks leave it out.</summary>
    FirstSet,
}

/// <summary>The story points of the snapshot and where they come from.</summary>
public sealed record StoryPointsAtCreation(decimal? Value, StoryPointsOrigin Origin)
{
    public static StoryPointsAtCreation None { get; } = new(null, StoryPointsOrigin.None);
}

/// <summary>Which story points an issue is described with: the value at creation, else the first one ever set; never the current one.</summary>
public static class StoryPointsResolver
{
    /// <param name="atCreation">The value at creation; <c>null</c> when empty or when the history could not be read.</param>
    /// <param name="changes">The changes of the story points in time order (<c>Value</c> is the value after the change).</param>
    public static StoryPointsAtCreation Resolve(decimal? atCreation, IReadOnlyList<(DateTimeOffset At, decimal? Value)> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        if (atCreation is { } initial)
        {
            return new StoryPointsAtCreation(initial, StoryPointsOrigin.Creation);
        }

        // OrderBy is stable: of several changes at the same moment the one that came first in the input is the first set.
        foreach (var change in changes.OrderBy(change => change.At))
        {
            if (change.Value is { } value)
            {
                return new StoryPointsAtCreation(value, StoryPointsOrigin.FirstSet);
            }
        }

        return StoryPointsAtCreation.None;
    }
}
