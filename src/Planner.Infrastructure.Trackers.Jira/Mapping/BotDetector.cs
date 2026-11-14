namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <summary>
/// Finds the automation accounts of an issue (plan 08, 8.8). An account is a bot when Jira says its <c>accountType</c> is <c>app</c>; the
/// type is known only for the authors of edits, so an assignee counts as a bot when that account is an app author somewhere in the same
/// request. The import gives these accounts <c>is_bot = true</c>, so they are never the primary person of an issue.
/// </summary>
internal static class BotDetector
{
    /// <param name="changelog">The edits of one issue.</param>
    /// <param name="knownApps">The app accounts seen as authors in the whole request (all issues of one call).</param>
    /// <param name="initialAssignee">The assignee since creation (not in the history when it was never reassigned).</param>
    /// <param name="initialAssigneeIsApp">Whether the field of the issue says that this assignee is an app account; then it is a bot, whether
    /// or not it authored a change anywhere. Only this yes-or-no is passed on, never the account type itself.</param>
    public static IReadOnlyCollection<string> Detect(
        NormalizedChangelog changelog, IReadOnlySet<string> knownApps, string? initialAssignee = null, bool initialAssigneeIsApp = false)
    {
        ArgumentNullException.ThrowIfNull(changelog);
        ArgumentNullException.ThrowIfNull(knownApps);

        var bots = new SortedSet<string>(changelog.AppAccountIds, StringComparer.Ordinal);
        if (initialAssignee is not null && (initialAssigneeIsApp || knownApps.Contains(initialAssignee)))
        {
            bots.Add(initialAssignee);
        }

        foreach (var change in changelog.Changes.Where(change => change.Field == Planner.Application.Abstractions.Trackers.Models.TrackerFields.Assignee))
        {
            foreach (var account in new[] { change.FromId, change.ToId })
            {
                if (account is not null && knownApps.Contains(account))
                {
                    bots.Add(account);
                }
            }
        }

        return bots;
    }
}
