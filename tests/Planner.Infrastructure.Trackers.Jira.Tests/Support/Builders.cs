using System.Text.Json;
using System.Text.Json.Nodes;
using Planner.Infrastructure.Trackers.Jira.Api;

namespace Planner.Infrastructure.Trackers.Jira.Tests.Support;

/// <summary>Small constructors of the raw Jira shapes, so that a test shows only what matters in it.</summary>
internal static class B
{
    public static JsonElement El(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>A moment as Jira's text (<c>2026-03-01T10:15:30.000+0200</c>).</summary>
    public static JsonElement Text(string moment) => El(JsonSerializer.Serialize(moment));

    public static JsonElement Epoch(DateTimeOffset moment) => El(moment.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static JiraChangeItem Item(string field, string? fieldId, string? from, string? fromString, string? to, string? toString)
        => new(field, fieldId, from, fromString, to, toString);

    public static JiraChangeItem Status(string from, string fromName, string to, string toName) => Item("status", "status", from, fromName, to, toName);

    public static JiraChangeItem Summary(string from, string to) => Item("summary", "summary", null, from, null, to);

    public static JiraChangeItem Labels(string from, string to) => Item("labels", "labels", null, from, null, to);

    public static JiraChangeItem ComponentAdded(string name) => Item("Component", "components", null, null, "10" + name.Length, name);

    public static JiraChangeItem ComponentRemoved(string name) => Item("Component", "components", "10" + name.Length, name, null, null);

    public static JiraChangeItem IssueType(string from, string to) => Item("issuetype", "issuetype", "1", from, "2", to);

    public static JiraChangeItem Description(string from, string to) => Item("description", "description", null, from, null, to);

    public static JiraChangeHistory History(string id, string created, params JiraChangeItem[] items)
        => new(id, new JiraAuthor("acc-1", "atlassian"), Text(created), [.. items]);

    public static JiraChangeHistory HistoryBy(string id, string created, string? authorId, string? authorType, params JiraChangeItem[] items)
        => new(id, authorId is null ? null : new JiraAuthor(authorId, authorType), Text(created), [.. items]);

    /// <summary>An issue of <c>issue/bulkfetch</c> with the fields a test cares about; everything else has a plain value.</summary>
    public static JiraIssue Issue(
        string id = "10001",
        string key = "DEMO-1",
        string issueType = "Task",
        string summary = "Summary",
        string statusId = "6",
        string statusName = "Done",
        string statusCategory = "done",
        string[]? components = null,
        string[]? labels = null,
        JsonNode? description = null,
        JsonNode? extra = null)
    {
        var fields = new JsonObject
        {
            ["summary"] = summary,
            ["description"] = description?.DeepClone(),
            ["issuetype"] = new JsonObject { ["name"] = issueType },
            ["priority"] = new JsonObject { ["name"] = "Medium" },
            ["components"] = new JsonArray([.. (components ?? []).Select(name => (JsonNode)new JsonObject { ["name"] = name })]),
            ["labels"] = new JsonArray([.. (labels ?? []).Select(label => (JsonNode)JsonValue.Create(label)!)]),
            ["status"] = new JsonObject { ["id"] = statusId, ["name"] = statusName, ["statusCategory"] = new JsonObject { ["key"] = statusCategory } },
            ["created"] = "2026-03-01T08:00:00.000+0000",
            ["updated"] = "2026-03-09T08:00:00.000+0000",
        };

        if (extra is JsonObject more)
        {
            foreach (var (name, value) in more.ToList())
            {
                fields[name] = value?.DeepClone();
            }
        }

        return new JiraIssue(id, key, El(fields.ToJsonString()));
    }
}
