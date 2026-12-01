using System.Globalization;
using System.Text.Json;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;
using Planner.Infrastructure.Trackers.Jira.Text;

namespace Planner.Infrastructure.Trackers.Jira.Mapping;

/// <summary>
/// Builds the normalized <see cref="TrackerIssue"/> from the current state of an issue (<c>issue/bulkfetch</c>) and its already normalized
/// history (plan 08, 8.5). Returns <c>null</c> when a required field is missing: the caller reports <c>tracker.bad_response</c>.
/// </summary>
internal static class JiraIssueMapper
{
    public static TrackerIssue? Map(
        JiraIssue raw,
        NormalizedChangelog changelog,
        StoryPointsField? storyPoints,
        IReadOnlySet<string> knownApps)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(changelog);
        ArgumentNullException.ThrowIfNull(knownApps);

        var fields = raw.Fields;
        if (fields.ValueKind != JsonValueKind.Object
            || Blank(raw.Id) is not { } id
            || Blank(raw.Key) is not { } key
            || Text(Property(fields, "issuetype"), "name") is not { } issueType
            || JiraTime.Parse(Property(fields, "created")) is not { } createdAt
            || JiraTime.Parse(Property(fields, "updated")) is not { } updatedAt
            || Property(fields, "status") is not { ValueKind: JsonValueKind.Object } status)
        {
            return null;
        }

        // Done is the built-in category of the status of the tracker ("done"); no role of a status is configured or followed.
        var isDone = IsDoneCategory(Text(Property(status, "statusCategory"), "key"));
        var (completedAt, completionBeforeCreated) = isDone ? CompletionOf(fields, createdAt) : (null, false);

        var summary = Property(fields, "summary") is { ValueKind: JsonValueKind.String } summaryValue ? summaryValue.GetString()!.Trim() : string.Empty;
        var description = DescriptionOf(Property(fields, "description"));
        var components = DistinctInOrder(NamesOf(Property(fields, "components")));
        var labels = LabelsOf(Property(fields, "labels"));
        var currentStoryPoints = storyPoints is null ? null : DecimalOf(Property(fields, storyPoints.Id));

        var currentState = new SnapshotSource(issueType, summary, labels, components, description);
        var reconstructed = SnapshotReconstructor.Reconstruct(currentState, changelog.Histories);

        var quality = (changelog.Readable, reconstructed.Changed) switch
        {
            (false, _) => SnapshotQuality.Unknown,
            (_, false) => SnapshotQuality.Reliable,
            _ => SnapshotVerifier.Verify(reconstructed.Snapshot, changelog.Histories, currentState)
                ? SnapshotQuality.Reconstructed
                : SnapshotQuality.Inconsistent,
        };

        // The initial assignee. Jira does not log an assignment made when the issue is created, so an issue that was never reassigned has no
        // assignee change at all: then the current assignee is the one it has had since creation. If the history has assignee changes, the
        // first one says who it was (its "from"; empty when nobody was assigned yet) and the current field is not looked at. Of the field
        // only the account id is read, never a name or an e-mail address.
        var firstAssignee = changelog.Changes.FirstOrDefault(change => change.Field == TrackerFields.Assignee);
        var assigneeField = firstAssignee is null ? Property(fields, "assignee") : null;
        var initialAssignee = firstAssignee is null ? Text(assigneeField, "accountId") : firstAssignee.FromId;

        // Of the field two things are read: the account id and, to tell a bot from a person, the account type. Only "app" means a bot; "atlassian",
        // "customer", a missing or an unknown type mean a person. The type itself is not kept anywhere: what is kept is "bot or not".
        var initialAssigneeIsApp = initialAssignee is not null
            && string.Equals(Text(assigneeField, "accountType"), "app", StringComparison.OrdinalIgnoreCase);
        var firstStoryPoints = changelog.Changes.FirstOrDefault(change => change.Field == TrackerFields.StoryPoints);

        // The story points at creation: what the first change replaced, or the current value when nothing ever changed them. When the
        // history could not be read the creation value is unknown, and the current one is not put in its place (it would leak the future).
        var initialStoryPoints = !changelog.Readable ? null : firstStoryPoints is null ? currentStoryPoints : DecimalOf(firstStoryPoints.From);

        return new TrackerIssue(
            ExternalId: id,
            Key: key,
            IssueType: issueType,
            Priority: Text(Property(fields, "priority"), "name"),
            ParentKey: Text(Property(fields, "parent"), "key"),
            Summary: summary,
            DescriptionPlain: description,
            Components: components,
            Labels: labels,
            CreatedAt: createdAt,
            UpdatedAt: updatedAt,
            IsDone: isDone,
            CompletedAt: completedAt,
            CompletionBeforeCreated: completionBeforeCreated,
            Resolution: Text(Property(fields, "resolution"), "name"),
            OriginalEstimateMinutes: MinutesOf(Property(fields, "timeoriginalestimate")),
            TimeSpentMinutes: MinutesOf(Property(fields, "timespent")),
            StoryPoints: currentStoryPoints,
            Snapshot: reconstructed.Snapshot,
            SnapshotQuality: quality,
            InitialAssigneeId: initialAssignee,
            InitialStoryPoints: initialStoryPoints,
            BotAccountIds: BotDetector.Detect(changelog, knownApps, initialAssignee, initialAssigneeIsApp),
            Changes: changelog.Changes);
    }

    /// <summary>
    /// An open issue as it is now (plan 17), from the fields of a search. Nothing about people is read. <c>null</c> when a required field is
    /// missing.
    /// </summary>
    public static TrackerBacklogIssue? MapOpen(JiraIssue raw, string? sprintFieldId, int position)
    {
        ArgumentNullException.ThrowIfNull(raw);

        var fields = raw.Fields;
        if (fields.ValueKind != JsonValueKind.Object
            || Blank(raw.Key) is not { } key
            || Text(Property(fields, "issuetype"), "name") is not { } issueType
            || Text(Property(fields, "status"), "name") is not { } status)
        {
            return null;
        }

        return new TrackerBacklogIssue(
            Key: key,
            Summary: Property(fields, "summary") is { ValueKind: JsonValueKind.String } summary ? summary.GetString()!.Trim() : string.Empty,
            DescriptionPlain: DescriptionOf(Property(fields, "description")),
            IssueType: issueType,
            Components: DistinctInOrder(NamesOf(Property(fields, "components"))),
            Labels: LabelsOf(Property(fields, "labels")),
            OriginalEstimateMinutes: MinutesOf(Property(fields, "timeoriginalestimate")),
            Status: status,
            SprintName: sprintFieldId is null ? null : SprintNameOf(Property(fields, sprintFieldId)),
            Position: position);
    }

    /// <summary>
    /// The running sprint of the Sprint field, else a planned one; closed sprints name nothing (the issue is back on the backlog).
    /// <b>verify</b>: the field is a list of objects with <c>name</c> and <c>state</c>.
    /// </summary>
    private static string? SprintNameOf(JsonElement? sprints)
    {
        if (sprints is not { ValueKind: JsonValueKind.Array } items)
        {
            return null;
        }

        foreach (var state in new[] { "active", "future" })
        {
            foreach (var item in items.EnumerateArray())
            {
                if (string.Equals(Text(item, "state"), state, StringComparison.OrdinalIgnoreCase) && Text(item, "name") is { } name)
                {
                    return name;
                }
            }
        }

        return null;
    }

    /// <summary>The components an issue has now (names, sorted): the starting point for the sets of the history.</summary>
    internal static IReadOnlyList<string> ComponentsOf(JsonElement fields)
        => [.. NameSets.Of(NamesOf(Property(fields, "components")))];

    /// <summary>The built-in category <c>done</c> of the status of the tracker (<c>new</c> and <c>indeterminate</c> are not done). Not a setting.</summary>
    internal static bool IsDoneCategory(string? key) => string.Equals(key?.Trim(), "done", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The completion date of a done issue (ADR 0014): the resolution date, else the date the status category became done; never the last
    /// update (it moves with every edit). A date earlier than the creation is not believed and the next one is tried; when only such dates
    /// are given, there is no date and the second result says that a date was given but was before the creation.
    /// </summary>
    internal static (DateTimeOffset? CompletedAt, bool BeforeCreated) CompletionOf(JsonElement fields, DateTimeOffset createdAt)
    {
        var beforeCreated = false;
        foreach (var name in new[] { "resolutiondate", "statuscategorychangedate" })
        {
            if (JiraTime.Parse(Property(fields, name)) is not { } date)
            {
                continue;
            }

            if (date < createdAt)
            {
                beforeCreated = true;
                continue;
            }

            return (date, false);
        }

        return (null, beforeCreated);
    }

    private static string DescriptionOf(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.Object } adf => AdfToPlainText.Convert(adf),
        { ValueKind: JsonValueKind.String } text => WikiToPlainText.Convert(text.GetString()),
        _ => string.Empty,
    };

    private static IEnumerable<string> NamesOf(JsonElement? array)
        => array is { ValueKind: JsonValueKind.Array } items
            ? items.EnumerateArray().Select(item => Text(item, "name")).OfType<string>()
            : [];

    /// <summary>Trimmed, without repeats (case ignored), in the order Jira gave them.</summary>
    private static List<string> DistinctInOrder(IEnumerable<string> names)
        => [.. names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static List<string> LabelsOf(JsonElement? array)
        => array is { ValueKind: JsonValueKind.Array } items
            ? DistinctInOrder(items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!))
            : [];

    /// <summary>Seconds to minutes, half away from zero; <c>null</c> stays <c>null</c>.</summary>
    internal static int? MinutesOf(JsonElement? seconds)
        => seconds is { ValueKind: JsonValueKind.Number } number && number.TryGetDecimal(out var value)
            ? (int)Math.Round(value / 60m, MidpointRounding.AwayFromZero)
            : null;

    private static decimal? DecimalOf(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.Number } number when number.TryGetDecimal(out var parsed) => parsed,
        { ValueKind: JsonValueKind.String } text => DecimalOf(text.GetString()),
        _ => null,
    };

    private static decimal? DecimalOf(string? text)
        => decimal.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static JsonElement? Property(JsonElement? parent, string name)
        => parent is { ValueKind: JsonValueKind.Object } element && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    private static string? Text(JsonElement? parent, string name)
        => Property(parent, name) is { ValueKind: JsonValueKind.String } value ? Blank(value.GetString()) : null;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
