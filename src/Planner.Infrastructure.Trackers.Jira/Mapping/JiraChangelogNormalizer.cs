using System.Globalization;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;
using Planner.Infrastructure.Trackers.Jira.Text;

namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <param name="StoryPoints">The Story Points field of the site, if it has one.</param>
/// <param name="CurrentComponents">The components the issue has now: the full sets of an edit are found by walking back from them.</param>
internal sealed record NormalizationContext(StoryPointsField? StoryPoints, IReadOnlyList<string> CurrentComponents);

/// <param name="Changes">The normalized changes in chronological order.</param>
/// <param name="Histories">The edits that touched a followed field, in chronological order, with their raw items (for the snapshot).</param>
/// <param name="Readable"><c>false</c> when an edit could not be placed in time (its moment is missing or not a date).</param>
/// <param name="AppAccountIds">The authors whose account type is <c>app</c>.</param>
internal sealed record NormalizedChangelog(
    IReadOnlyList<TrackerChange> Changes,
    IReadOnlyList<ParsedHistory> Histories,
    bool Readable,
    IReadOnlySet<string> AppAccountIds)
{
    public static NormalizedChangelog Empty { get; } = new([], [], true, new HashSet<string>(StringComparer.Ordinal));
}

/// <summary>
/// Turns the edits of an issue as Jira keeps them into the normalized <see cref="TrackerChange"/> list (plan 08, 8.5): UTC moments, ordered
/// by <c>(created, id)</c>, only the followed fields, no names or e-mail addresses (assignee names are dropped, authors are account ids).
/// </summary>
internal static class JiraChangelogNormalizer
{
    public static NormalizedChangelog Normalize(IEnumerable<JiraChangeHistory> histories, NormalizationContext context)
    {
        ArgumentNullException.ThrowIfNull(histories);
        ArgumentNullException.ThrowIfNull(context);

        var readable = true;
        var apps = new HashSet<string>(StringComparer.Ordinal);
        var parsed = new List<ParsedHistory>();

        foreach (var history in histories)
        {
            var authorId = Blank(history.Author?.AccountId);
            if (authorId is not null && string.Equals(history.Author?.AccountType, "app", StringComparison.OrdinalIgnoreCase))
            {
                apps.Add(authorId);
            }

            var items = ParseItems(history.Items, context.StoryPoints);
            if (items.Count == 0)
            {
                continue;
            }

            if (JiraTime.Parse(history.Created) is not { } at)
            {
                readable = false;
                continue;
            }

            parsed.Add(new ParsedHistory(at, Blank(history.Id), authorId, items));
        }

        var ordered = parsed
            .OrderBy(history => history.At)
            .ThenBy(history => IdOrder(history.Id).Numeric)
            .ThenBy(history => IdOrder(history.Id).Text, StringComparer.Ordinal)
            .ToList();

        var componentSets = WalkComponentsBack(ordered, context.CurrentComponents);
        var changes = new List<TrackerChange>();

        for (var index = 0; index < ordered.Count; index++)
        {
            var history = ordered[index];
            var componentsDone = false;

            foreach (var item in history.Items)
            {
                if (item.Kind == JiraFieldKind.Components)
                {
                    if (!componentsDone)
                    {
                        var (before, after) = componentSets[index];
                        changes.Add(Change(history, item, context, from: before, to: after));
                        componentsDone = true;
                    }

                    continue;
                }

                changes.Add(Convert(history, item, context));
            }
        }

        return new NormalizedChangelog(changes, ordered, readable, apps);
    }

    private static List<ParsedItem> ParseItems(List<JiraChangeItem>? items, StoryPointsField? storyPoints)
    {
        List<ParsedItem> result = [];
        foreach (var item in items ?? [])
        {
            if (JiraFieldMap.KindOf(item, storyPoints) is { } kind)
            {
                var fieldId = Blank(item.FieldId) ?? JiraFieldMap.CanonicalId(kind, storyPoints);
                result.Add(new ParsedItem(kind, fieldId, item.From, item.FromText, item.To, item.ToText));
            }
        }

        return result;
    }

    private static TrackerChange Convert(ParsedHistory history, ParsedItem item, NormalizationContext context)
        => item.Kind switch
        {
            // Status ids and names; the chain they form is checked by the issue mapper.
            JiraFieldKind.Status => Change(history, item, context, fromId: Blank(item.From), from: Blank(item.FromText), toId: Blank(item.To), to: Blank(item.ToText)),

            // An account id or null ("unassigned"); the display names that Jira sends along are dropped.
            JiraFieldKind.Assignee => Change(history, item, context, fromId: Blank(item.From), toId: Blank(item.To)),

            JiraFieldKind.StoryPoints => Change(history, item, context, from: NormalizeNumber(item.FromText), to: NormalizeNumber(item.ToText)),

            JiraFieldKind.Labels => Change(
                history, item, context, from: NameSets.Join(NameSets.OfLabels(item.FromText)), to: NameSets.Join(NameSets.OfLabels(item.ToText))),

            JiraFieldKind.Description => Change(
                history, item, context, from: NullIfEmpty(WikiToPlainText.Convert(item.FromText)), to: NullIfEmpty(WikiToPlainText.Convert(item.ToText))),

            _ => Change(history, item, context, from: Blank(item.FromText), to: Blank(item.ToText)),
        };

    private static TrackerChange Change(
        ParsedHistory history,
        ParsedItem item,
        NormalizationContext context,
        string? fromId = null,
        string? from = null,
        string? toId = null,
        string? to = null)
        => new(history.At, item.FieldId, JiraFieldMap.NormalizedName(item.Kind), fromId, from, toId, to, history.AuthorId);

    /// <summary>
    /// The component sets before and after each edit that changed components, found by walking back from the current set: an item adds
    /// the component of <c>toString</c> and removes the one of <c>fromString</c>.
    /// </summary>
    private static Dictionary<int, (string Before, string After)> WalkComponentsBack(List<ParsedHistory> histories, IReadOnlyList<string> current)
    {
        var set = NameSets.Of(current);
        var result = new Dictionary<int, (string, string)>();

        for (var index = histories.Count - 1; index >= 0; index--)
        {
            var items = histories[index].Items.Where(item => item.Kind == JiraFieldKind.Components).ToList();
            if (items.Count == 0)
            {
                continue;
            }

            var after = NameSets.Join(set);
            foreach (var item in Enumerable.Reverse(items))
            {
                NameSets.UndoComponent(set, item);
            }

            result[index] = (NameSets.Join(set), after);
        }

        return result;
    }

    /// <summary>A number in the invariant culture without trailing zeros (<c>"5.0"</c> becomes <c>"5"</c>); <c>null</c> for no number.</summary>
    internal static string? NormalizeNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? value.ToString("0.############################", CultureInfo.InvariantCulture)
            : null;
    }

    private static (long Numeric, string Text) IdOrder(string? id)
        => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? (number, string.Empty) : (long.MaxValue, id ?? string.Empty);

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;
}
