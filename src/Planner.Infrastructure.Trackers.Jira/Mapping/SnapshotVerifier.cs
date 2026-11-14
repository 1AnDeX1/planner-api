using Planner.Domain.Issues;

namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <summary>
/// Checks a reconstructed snapshot <b>forwards</b> (plan 08, 8.7): the edits are applied to it in chronological order and the result must be
/// the current state, for type, summary, labels and components (text compared after <c>Trim()</c> without regard to case, lists as sets).
/// The description is not compared: the current one comes from ADF and the old ones from wiki markup, so the texts differ even when nothing
/// is wrong; the description only feeds the tokens.
/// </summary>
internal static class SnapshotVerifier
{
    public static bool Verify(CreationSnapshot snapshot, IReadOnlyList<ParsedHistory> histories, SnapshotSource current)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(histories);
        ArgumentNullException.ThrowIfNull(current);

        var issueType = snapshot.IssueType;
        var summary = snapshot.Summary;
        var labels = NameSets.Of(snapshot.Labels);
        var components = NameSets.Of(snapshot.Components);

        foreach (var history in histories)
        {
            foreach (var item in history.Items)
            {
                switch (item.Kind)
                {
                    case JiraFieldKind.IssueType:
                        issueType = item.ToText?.Trim() ?? string.Empty;
                        break;
                    case JiraFieldKind.Summary:
                        summary = item.ToText?.Trim() ?? string.Empty;
                        break;
                    case JiraFieldKind.Labels:
                        labels = NameSets.OfLabels(item.ToText);
                        break;
                    case JiraFieldKind.Components:
                        NameSets.RedoComponent(components, item);
                        break;
                }
            }
        }

        return SameText(issueType, current.IssueType)
               && SameText(summary, current.Summary)
               && labels.SetEquals(NameSets.Of(current.Labels))
               && components.SetEquals(NameSets.Of(current.Components));
    }

    private static bool SameText(string left, string right)
        => string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
}
