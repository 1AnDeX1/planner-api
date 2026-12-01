using System.Text.Json;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;

namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <summary>
/// Which of the Story Points fields of a site an issue uses. Jira Cloud has two of them: team-managed projects fill "Story point estimate",
/// company-managed ones "Story Points", and a site with both kinds of projects has both fields. So the choice is made issue by issue: the
/// first field that has a value now, else the first one the history mentions, else the first one (nothing to read either way).
/// </summary>
internal static class JiraStoryPointsChoice
{
    public static StoryPointsField? Choose(IReadOnlyList<StoryPointsField> candidates, JsonElement issueFields, IReadOnlyList<JiraChangeHistory> history)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(history);

        if (candidates.Count < 2)
        {
            return candidates.Count == 0 ? null : candidates[0];
        }

        return candidates.FirstOrDefault(field => HasValue(issueFields, field))
               ?? candidates.FirstOrDefault(field => history.Any(edit => edit.Items?.Any(item => JiraFieldMap.KindOf(item, field) == JiraFieldKind.StoryPoints) == true))
               ?? candidates[0];
    }

    private static bool HasValue(JsonElement fields, StoryPointsField field)
        => fields.ValueKind == JsonValueKind.Object
           && fields.TryGetProperty(field.Id, out var value)
           && value.ValueKind is JsonValueKind.Number or JsonValueKind.String;
}
