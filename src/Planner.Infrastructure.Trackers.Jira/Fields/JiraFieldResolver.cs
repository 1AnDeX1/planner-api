using Microsoft.Extensions.Logging;
using Planner.Infrastructure.Trackers.Jira.Api;

namespace Planner.Infrastructure.Trackers.Jira.Fields;

/// <summary>The fields of Jira Software the backlog needs (plan 17); each is <c>null</c> when the site has none.</summary>
internal sealed record AgileFields(string? SprintFieldId, string? RankFieldId);

/// <summary>A field that holds story points on a site: its id and the name it has in the change history.</summary>
internal sealed record StoryPointsField(string Id, string? Name);

/// <summary>
/// Finds the Story Points field of a site. Jira has no fixed id for it (it is a custom field), so the list of fields is searched for
/// <c>Story point estimate</c> first and <c>Story Points</c> second, a field with a numeric schema. Both are returned when the site has
/// both (<see cref="Mapping.JiraStoryPointsChoice"/> picks one for each issue). Several fields of one name: the one with the smallest id,
/// with a warning. An id from the configuration overrides the search.
/// </summary>
internal static partial class JiraFieldResolver
{
    private const string EstimateName = "Story point estimate";
    private const string PointsName = "Story Points";

    public static IReadOnlyList<StoryPointsField> Resolve(IReadOnlyList<JiraFieldDefinition> fields, string? configuredId, ILogger logger)
    {
        if (!string.IsNullOrWhiteSpace(configuredId))
        {
            var id = configuredId.Trim();
            var name = fields.FirstOrDefault(field => string.Equals(field.Id, id, StringComparison.Ordinal))?.Name;
            return [new StoryPointsField(id, name)];
        }

        var found = new List<StoryPointsField>();
        foreach (var wanted in new[] { EstimateName, PointsName })
        {
            var candidates = fields
                .Where(field => !string.IsNullOrWhiteSpace(field.Id)
                                && string.Equals(field.Name?.Trim(), wanted, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(field.Schema?.Type, "number", StringComparison.OrdinalIgnoreCase))
                .OrderBy(field => field.Id, IdComparer.Instance)
                .ToList();

            if (candidates.Count == 0)
            {
                continue;
            }

            if (candidates.Count > 1)
            {
                LogAmbiguous(logger, candidates.Count, wanted);
            }

            found.Add(new StoryPointsField(candidates[0].Id!, candidates[0].Name?.Trim()));
        }

        return found;
    }

    [LoggerMessage(EventId = 4101, Level = LogLevel.Warning, Message = "jira.story_points_ambiguous: {Count} fields are named '{FieldName}'; the one with the smallest id is used")]
    private static partial void LogAmbiguous(ILogger logger, int count, string fieldName);

    /// <summary>Orders <c>customfield_10016</c> before <c>customfield_10020</c> (by the number), anything else as text.</summary>
    private sealed class IdComparer : IComparer<string?>
    {
        public static IdComparer Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            var left = Number(x);
            var right = Number(y);
            return left is not null && right is not null && left != right
                ? left.Value.CompareTo(right.Value)
                : string.CompareOrdinal(x, y);
        }

        private static long? Number(string? id)
        {
            var digits = id is null ? string.Empty : new string([.. id.Reverse().TakeWhile(char.IsAsciiDigit).Reverse()]);
            return long.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
        }
    }
}
