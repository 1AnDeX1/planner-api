using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;

namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <summary>The fields of a Jira issue that the adapter follows through the change history.</summary>
internal enum JiraFieldKind
{
    Status,
    Assignee,
    StoryPoints,
    Summary,
    Description,
    Labels,
    Components,
    IssueType,
    Priority,
    Resolution,
}

/// <summary>What Jira calls the tracked fields (ids and names) and how they are named in the normalized model.</summary>
internal static class JiraFieldMap
{
    /// <summary>The ids of the history fields Jira allows per request is limited (10), the nine system fields leave room for Story Points.</summary>
    public const int MaxChangelogFieldIds = 10;

    private static readonly Dictionary<string, JiraFieldKind> ById = new(StringComparer.OrdinalIgnoreCase)
    {
        ["status"] = JiraFieldKind.Status,
        ["assignee"] = JiraFieldKind.Assignee,
        ["summary"] = JiraFieldKind.Summary,
        ["description"] = JiraFieldKind.Description,
        ["labels"] = JiraFieldKind.Labels,
        ["components"] = JiraFieldKind.Components,
        ["issuetype"] = JiraFieldKind.IssueType,
        ["priority"] = JiraFieldKind.Priority,
        ["resolution"] = JiraFieldKind.Resolution,
    };

    // Jira names the history field of components "Component", the others after their ids; a part of the items has no field id at all.
    private static readonly Dictionary<string, JiraFieldKind> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["status"] = JiraFieldKind.Status,
        ["assignee"] = JiraFieldKind.Assignee,
        ["summary"] = JiraFieldKind.Summary,
        ["description"] = JiraFieldKind.Description,
        ["labels"] = JiraFieldKind.Labels,
        ["component"] = JiraFieldKind.Components,
        ["components"] = JiraFieldKind.Components,
        ["issuetype"] = JiraFieldKind.IssueType,
        ["issue type"] = JiraFieldKind.IssueType,
        ["priority"] = JiraFieldKind.Priority,
        ["resolution"] = JiraFieldKind.Resolution,
    };

    private static readonly (JiraFieldKind Kind, string Normalized, string CanonicalId)[] SystemFields =
    [
        (JiraFieldKind.Status, TrackerFields.Status, "status"),
        (JiraFieldKind.Assignee, TrackerFields.Assignee, "assignee"),
        (JiraFieldKind.Summary, TrackerFields.Summary, "summary"),
        (JiraFieldKind.Description, TrackerFields.Description, "description"),
        (JiraFieldKind.Labels, TrackerFields.Labels, "labels"),
        (JiraFieldKind.Components, TrackerFields.Components, "components"),
        (JiraFieldKind.IssueType, TrackerFields.IssueType, "issuetype"),
        (JiraFieldKind.Priority, TrackerFields.Priority, "priority"),
        (JiraFieldKind.Resolution, TrackerFields.Resolution, "resolution"),
    ];

    /// <summary>The kind of an item of the history, or <c>null</c> when the adapter does not follow that field.</summary>
    public static JiraFieldKind? KindOf(JiraChangeItem item, StoryPointsField? storyPoints)
    {
        if (!string.IsNullOrWhiteSpace(item.FieldId))
        {
            var id = item.FieldId.Trim();
            if (storyPoints is not null && string.Equals(id, storyPoints.Id, StringComparison.OrdinalIgnoreCase))
            {
                return JiraFieldKind.StoryPoints;
            }

            // A field id that is known but not tracked is not looked up by its name: "customfield_..." is somebody else's field.
            return ById.TryGetValue(id, out var byId) ? byId : null;
        }

        var name = item.Field?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (storyPoints?.Name is { } storyPointsName && string.Equals(name, storyPointsName, StringComparison.OrdinalIgnoreCase))
        {
            return JiraFieldKind.StoryPoints;
        }

        return ByName.TryGetValue(name, out var byName) ? byName : null;
    }

    public static string NormalizedName(JiraFieldKind kind)
        => kind == JiraFieldKind.StoryPoints
            ? TrackerFields.StoryPoints
            : SystemFields.First(field => field.Kind == kind).Normalized;

    /// <summary>The id Jira uses for the field, for a change whose item had none.</summary>
    public static string CanonicalId(JiraFieldKind kind, StoryPointsField? storyPoints)
        => kind == JiraFieldKind.StoryPoints
            ? storyPoints?.Id ?? TrackerFields.StoryPoints
            : SystemFields.First(field => field.Kind == kind).CanonicalId;

    /// <summary>The <c>fieldIds</c> of <c>changelog/bulkfetch</c>: the nine system fields and, when the site has one, Story Points (10 at most).</summary>
    public static IReadOnlyList<string> ChangelogFieldIds(StoryPointsField? storyPoints)
    {
        List<string> ids = [.. SystemFields.Select(field => field.CanonicalId)];
        if (storyPoints is not null)
        {
            ids.Add(storyPoints.Id);
        }

        return ids;
    }

    /// <summary>
    /// The <c>fields</c> of <c>issue/bulkfetch</c>. Of the people fields only <c>assignee</c> is asked for, and only its <c>accountId</c> is read
    /// (the assignee since creation of an issue that was never reassigned, which Jira does not log); <c>creator</c> and <c>reporter</c> are left out.
    /// </summary>
    public static IReadOnlyList<string> IssueFields(StoryPointsField? storyPoints)
    {
        List<string> fields =
        [
            "summary", "description", "issuetype", "priority", "components", "labels", "parent", "status", "resolution",
            "created", "updated", "timeoriginalestimate", "timespent", "assignee",
        ];
        if (storyPoints is not null)
        {
            fields.Add(storyPoints.Id);
        }

        return fields;
    }
}
