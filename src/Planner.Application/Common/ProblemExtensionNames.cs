namespace Planner.Application.Common;

/// <summary>
/// The names of the additional members of a problem response (<see cref="Error.Extensions"/>, docs/error-codes.md). Clients ignore the
/// ones they do not know.
/// </summary>
public static class ProblemExtensionNames
{
    /// <summary>A text: the key of the issue that exists in the tracker although the request failed.</summary>
    public const string IssueKey = "issueKey";

    /// <summary>A list of texts: the issue types the project offers.</summary>
    public const string AvailableIssueTypes = "availableIssueTypes";

    /// <summary>A list of texts: what the tracker said it did not accept, cleaned and shortened. Never logged.</summary>
    public const string TrackerMessages = "trackerMessages";

    /// <summary>The tasks of a sprint plan that cannot take part, each with its reason (the shape of <c>result.excluded</c>).</summary>
    public const string Excluded = "excluded";
}
