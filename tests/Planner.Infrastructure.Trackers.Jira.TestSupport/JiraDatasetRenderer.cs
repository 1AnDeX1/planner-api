using System.Globalization;
using System.Text.Json.Nodes;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Jira.TestSupport;

/// <summary>
/// Turns the issues of the demo tracker into what Jira Cloud would answer (plan 08, test 14): the current state as <c>issue/bulkfetch</c> shows
/// it, the history as <c>changelog/bulkfetch</c> shows it. The adapter reads this back, so what comes out must equal what went in.
/// <para>
/// Differences from the demo tracker that Jira forces: ids are unique across projects (the demo numbers every project alike, so the ids of the
/// second project are shifted by one million per project), the description is an Atlassian Document Format document with a mention that must
/// be dropped, the people carry names and e-mail addresses that must never reach the model, and the history of an issue always holds one edit
/// by the automation account (a priority edit when it authored nothing else), because Jira shows the bot only as the author of an edit.
/// </para>
/// </summary>
public static class JiraDatasetRenderer
{
    public const string StoryPointsFieldId = "customfield_10016";
    public const string StoryPointsFieldName = "Story point estimate";
    public const string TimeZone = "Europe/Kyiv";


    private const long ProjectIdShift = 1_000_000;

    /// <summary>Jira's id of an issue: the demo id, moved by the position of the project.</summary>
    public static string JiraId(int projectIndex, string demoId)
        => (projectIndex * ProjectIdShift + long.Parse(demoId, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture);

    /// <summary>Jira writes moments like <c>2026-03-01T10:15:30.000+0000</c> (the offset without a colon).</summary>
    public static string Stamp(DateTimeOffset moment)
        => moment.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture) + "+0000";

    public static string StatusCategoryKey(TrackerCategory category) => category switch
    {
        TrackerCategory.ToDo => "new",
        TrackerCategory.InProgress => "indeterminate",
        TrackerCategory.Done => "done",
        _ => "undefined",
    };

    public static JsonObject Project(FakeProjectData project) => new()
    {
        ["self"] = "https://jira.example/rest/api/3/project/" + project.ExternalId,
        ["id"] = project.ExternalId,
        ["key"] = project.Key,
        ["name"] = project.Name,
        ["projectTypeKey"] = "software",
    };

    /// <summary>One entry per issue type, each with its own statuses; the second type lists them in another order, with a repeat.</summary>
    public static JsonArray StatusesByIssueType(FakeProjectData project)
    {
        JsonArray Statuses(IEnumerable<TrackerStatus> statuses) => new([.. statuses.Select(status => (JsonNode)new JsonObject
        {
            ["id"] = status.ExternalId,
            ["name"] = status.Name,
            ["description"] = string.Empty,
            ["statusCategory"] = new JsonObject
            {
                ["id"] = (int)status.Category + 1,
                ["key"] = StatusCategoryKey(status.Category),
                ["name"] = status.Category.ToString(),
            },
        })]);

        return
        [
            new JsonObject { ["id"] = "10000", ["name"] = "Task", ["subtask"] = false, ["statuses"] = Statuses(project.Statuses) },
            new JsonObject { ["id"] = "10001", ["name"] = "Bug", ["subtask"] = false, ["statuses"] = Statuses(project.Statuses.Reverse().Take(4)) },
        ];
    }

    public static JsonArray Fields() =>
    [
        new JsonObject { ["id"] = "summary", ["name"] = "Summary", ["custom"] = false, ["schema"] = new JsonObject { ["type"] = "string", ["system"] = "summary" } },
        new JsonObject { ["id"] = "customfield_10020", ["name"] = "Sprint", ["custom"] = true, ["schema"] = new JsonObject { ["type"] = "array", ["items"] = "json" } },
        new JsonObject
        {
            ["id"] = StoryPointsFieldId,
            ["name"] = StoryPointsFieldName,
            ["custom"] = true,
            ["schema"] = new JsonObject { ["type"] = "number", ["custom"] = "com.atlassian.jira.plugin.system.customfieldtypes:float", ["customId"] = 10016 },
        },
    ];

    /// <summary>The issue as <c>issue/bulkfetch</c> returns it: the system fields, Story Points, and people with names and e-mail addresses (never read).</summary>
    public static JsonObject Issue(int projectIndex, FakeProjectData project, TrackerIssue issue)
    {
        var fields = new JsonObject
        {
            ["summary"] = issue.Summary,
            ["description"] = issue.DescriptionPlain.Length == 0 ? null : Description(issue.DescriptionPlain),
            ["issuetype"] = new JsonObject { ["id"] = "10000", ["name"] = issue.IssueType },
            ["priority"] = issue.Priority is null ? null : new JsonObject { ["name"] = issue.Priority },
            ["components"] = new JsonArray([.. issue.Components.Select(name => (JsonNode)new JsonObject { ["name"] = name })]),
            ["labels"] = new JsonArray([.. issue.Labels.Select(label => (JsonNode)JsonValue.Create(label)!)]),
            ["parent"] = issue.ParentKey is null ? null : new JsonObject { ["key"] = issue.ParentKey },
            ["status"] = new JsonObject
            {
                ["id"] = issue.CurrentStatus.ExternalId,
                ["name"] = issue.CurrentStatus.Name,
                ["statusCategory"] = new JsonObject { ["key"] = StatusCategoryKey(issue.CurrentStatusCategory) },
            },
            ["resolution"] = issue.Resolution is null ? null : new JsonObject { ["name"] = issue.Resolution },
            ["created"] = Stamp(issue.CreatedAt),
            ["updated"] = Stamp(issue.UpdatedAt),
            ["timeoriginalestimate"] = issue.OriginalEstimateMinutes is { } estimate ? estimate * 60 : null,
            ["timespent"] = issue.TimeSpentMinutes is { } spent ? spent * 60 : null,
            [StoryPointsFieldId] = issue.StoryPoints is { } points ? JsonValue.Create(points) : null,
            ["creator"] = Person("acc-1"),
            ["reporter"] = Person("acc-2"),
            ["assignee"] = CurrentAssignee(issue) is { } assignee ? Person(assignee) : null,
        };

        return new JsonObject
        {
            ["id"] = JiraId(projectIndex, issue.ExternalId),
            ["key"] = issue.Key,
            ["self"] = "https://jira.example/rest/api/3/issue/" + JiraId(projectIndex, issue.ExternalId),
            ["fields"] = fields,
        };
    }

    /// <summary>
    /// The assignee of the issue now: the one the last assignee change names (or the one it has had since creation when there are no changes:
    /// the demo tracker assigns nobody at creation, so that is <c>InitialAssigneeId</c>). Jira shows it in <c>fields.assignee</c> with name and e-mail.
    /// </summary>
    private static string? CurrentAssignee(TrackerIssue issue)
        => issue.Changes.LastOrDefault(change => change.Field == TrackerFields.Assignee) is { } last ? last.ToId : issue.InitialAssigneeId;

    /// <summary>An ADF document: one paragraph with the text and a mention of a person (which the plain text must not contain).</summary>
    public static JsonObject Description(string text) => new()
    {
        ["type"] = "doc",
        ["version"] = 1,
        ["content"] = new JsonArray(
            new JsonObject
            {
                ["type"] = "paragraph",
                ["content"] = new JsonArray(
                    new JsonObject { ["type"] = "text", ["text"] = text },
                    new JsonObject
                    {
                        ["type"] = "mention",
                        ["attrs"] = new JsonObject { ["id"] = "acc-1", ["text"] = "@" + Roster.People[0].DisplayName },
                    }),
            }),
    };

    /// <summary>
    /// The edits of an issue as <c>changelog/bulkfetch</c> returns them. <paramref name="epochMilliseconds"/> writes the moments as numbers
    /// instead of texts (Jira is not said to do the one or the other, the adapter must read both). Only items of the asked <paramref name="fieldIds"/> appear.
    /// </summary>
    public static JsonObject Changelog(int projectIndex, TrackerIssue issue, IReadOnlyCollection<string>? fieldIds, bool epochMilliseconds)
    {
        var histories = new List<JsonObject>();
        var historyId = 10_000;

        foreach (var change in IssueWithBotEdit(issue))
        {
            if (Item(change) is not { } item)
            {
                continue;
            }

            if (fieldIds is not null && !fieldIds.Contains(item["fieldId"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            histories.Add(new JsonObject
            {
                ["id"] = (++historyId).ToString(CultureInfo.InvariantCulture),
                ["author"] = change.AuthorId is null ? null : Author(change.AuthorId, issue.BotAccountIds.Contains(change.AuthorId)),
                ["created"] = epochMilliseconds ? JsonValue.Create(change.At.ToUnixTimeMilliseconds()) : JsonValue.Create(Stamp(change.At)),
                ["items"] = new JsonArray(item),
            });
        }

        return new JsonObject
        {
            ["issueId"] = JiraId(projectIndex, issue.ExternalId),
            ["changeHistories"] = new JsonArray([.. histories]),
        };
    }

    /// <summary>The changes of the demo tracker plus, when the bot authored none, an edit of the priority by the bot (it shows the bot to Jira's reader).</summary>
    public static IReadOnlyList<TrackerChange> IssueWithBotEdit(TrackerIssue issue)
    {
        if (issue.BotAccountIds.Count == 0 || issue.Changes.Any(change => change.AuthorId is not null && issue.BotAccountIds.Contains(change.AuthorId)))
        {
            return issue.Changes;
        }

        var current = issue.Priority ?? "Medium";
        var previous = string.Equals(current, "Medium", StringComparison.Ordinal) ? "Low" : "Medium";
        var edit = new TrackerChange(
            issue.CreatedAt.AddMinutes(1), "priority", TrackerFields.Priority, null, previous, null, current, issue.BotAccountIds.First());

        return [.. issue.Changes.Append(edit).OrderBy(change => change.At)];
    }

    public static JsonObject User(string accountId, string displayName, bool isBot, bool active = true) => new()
    {
        ["accountId"] = accountId,
        ["accountType"] = isBot ? "app" : "atlassian",
        ["displayName"] = displayName,
        ["emailAddress"] = accountId + "@example.com",
        ["active"] = active,
        ["timeZone"] = TimeZone,
    };

    public static JsonObject Person(string accountId)
    {
        var person = Roster.People.FirstOrDefault(candidate => candidate.ExternalAccountId == accountId);
        return User(accountId, person?.DisplayName ?? accountId, person?.IsBot ?? false);
    }

    private static JsonObject Author(string accountId, bool isBot)
    {
        var person = Person(accountId);
        person["accountType"] = isBot ? "app" : "atlassian";
        return person;
    }

    private static JsonObject? Item(TrackerChange change)
    {
        switch (change.Field)
        {
            case TrackerFields.Status:
                return new JsonObject
                {
                    ["field"] = "status",
                    ["fieldId"] = "status",
                    ["fieldtype"] = "jira",
                    ["from"] = change.FromId,
                    ["fromString"] = change.From,
                    ["to"] = change.ToId,
                    ["toString"] = change.To,
                };
            case TrackerFields.Assignee:
                return new JsonObject
                {
                    ["field"] = "assignee",
                    ["fieldId"] = "assignee",
                    ["fieldtype"] = "jira",
                    ["from"] = change.FromId,
                    ["fromString"] = change.FromId is null ? null : Person(change.FromId)["displayName"]!.GetValue<string>(),
                    ["to"] = change.ToId,
                    ["toString"] = change.ToId is null ? null : Person(change.ToId)["displayName"]!.GetValue<string>(),
                };
            case TrackerFields.StoryPoints:
                return new JsonObject
                {
                    ["field"] = StoryPointsFieldName,
                    ["fieldId"] = StoryPointsFieldId,
                    ["fieldtype"] = "custom",
                    ["from"] = null,
                    ["fromString"] = AsJiraNumber(change.From),
                    ["to"] = null,
                    ["toString"] = AsJiraNumber(change.To),
                };
            case TrackerFields.Priority:
                return new JsonObject
                {
                    ["field"] = "priority",
                    ["fieldId"] = "priority",
                    ["fieldtype"] = "jira",
                    ["from"] = null,
                    ["fromString"] = change.From,
                    ["to"] = null,
                    ["toString"] = change.To,
                };
            default:
                return null;
        }
    }

    /// <summary>Jira writes a number field as <c>5.0</c>.</summary>
    private static string? AsJiraNumber(string? invariantNumber)
        => invariantNumber is null ? null : decimal.Parse(invariantNumber, CultureInfo.InvariantCulture).ToString("0.0", CultureInfo.InvariantCulture);
}
