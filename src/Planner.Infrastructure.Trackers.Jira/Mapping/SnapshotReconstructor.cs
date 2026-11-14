using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Jira.Text;

namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <summary>The followed fields of an issue as it is now (what the creation snapshot is rebuilt from, and checked against).</summary>
internal sealed record SnapshotSource(string IssueType, string Summary, IReadOnlyList<string> Labels, IReadOnlyList<string> Components, string Description);

/// <param name="Snapshot">What the issue looked like when it was created.</param>
/// <param name="Changed">Whether any snapshot field (type, summary, labels, components, description) was edited since: if not, the snapshot is the current state.</param>
internal sealed record ReconstructedSnapshot(CreationSnapshot Snapshot, bool Changed);

/// <summary>
/// Jira does not give the state of an issue at its creation, so it is rebuilt <b>backwards</b> from the current one (plan 08, 8.7): the edits are
/// undone from the newest to the oldest, each field taking the value that the edit replaced.
/// </summary>
internal static class SnapshotReconstructor
{
    public static ReconstructedSnapshot Reconstruct(SnapshotSource current, IReadOnlyList<ParsedHistory> histories)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(histories);

        var issueType = current.IssueType;
        var summary = current.Summary;
        var description = current.Description;
        var labels = NameSets.Of(current.Labels);
        var components = NameSets.Of(current.Components);
        bool typeTouched = false, summaryTouched = false, descriptionTouched = false, labelsTouched = false, componentsTouched = false;

        foreach (var history in Enumerable.Reverse(histories))
        {
            foreach (var item in Enumerable.Reverse(history.Items))
            {
                switch (item.Kind)
                {
                    case JiraFieldKind.IssueType:
                        issueType = item.FromText?.Trim() ?? string.Empty;
                        typeTouched = true;
                        break;
                    case JiraFieldKind.Summary:
                        summary = item.FromText?.Trim() ?? string.Empty;
                        summaryTouched = true;
                        break;
                    case JiraFieldKind.Description:
                        description = WikiToPlainText.Convert(item.FromText);
                        descriptionTouched = true;
                        break;
                    case JiraFieldKind.Labels:
                        labels = NameSets.OfLabels(item.FromText);
                        labelsTouched = true;
                        break;
                    case JiraFieldKind.Components:
                        NameSets.UndoComponent(components, item);
                        componentsTouched = true;
                        break;
                }
            }
        }

        var snapshot = new CreationSnapshot(
            typeTouched ? issueType : current.IssueType,
            componentsTouched ? [.. components] : current.Components,
            labelsTouched ? [.. labels] : current.Labels,
            summaryTouched ? summary : current.Summary,
            descriptionTouched ? description : current.Description);

        return new ReconstructedSnapshot(snapshot, typeTouched || summaryTouched || descriptionTouched || labelsTouched || componentsTouched);
    }
}
