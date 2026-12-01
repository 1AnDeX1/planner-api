using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;

namespace Planner.Application.Features.Backlog;

/// <summary>Error codes of the backlog use cases (docs/error-codes.md); the codes of the tracker are in <c>TrackerErrors</c>.</summary>
public static class BacklogErrors
{
    /// <summary>The tracker has no issue with this key in the project.</summary>
    public const string IssueNotFoundInTrackerCode = "issue.not_found_in_tracker";
}

internal static class BacklogTracker
{
    /// <summary>The tracker of the project, refused with <c>tracker.unsupported</c> when it cannot list open issues.</summary>
    public static async Task<Result<ProjectTracker>> ResolveBacklogAsync(this ProjectTrackerResolver resolver, Guid projectId, CancellationToken ct)
    {
        var resolved = await resolver.ResolveAsync(projectId, ct);
        if (resolved.IsFailure)
        {
            return resolved;
        }

        return resolved.Value.Adapter.Capabilities.SupportsBacklog ? resolved : TrackerErrors.Unsupported();
    }

    /// <summary>At most <paramref name="length"/> characters, never half of a surrogate pair.</summary>
    public static string Clip(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }

        return text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }
}
