using System.Globalization;
using System.Text.Json.Nodes;

namespace Planner.JiraSeed;

/// <summary>
/// The bodies of the four requests that write (REST API v3). <b>TODO(verify)</b>: the shapes follow the documentation of Atlassian; what a
/// live site accepts is recorded in <c>docs/jira-smoke.md</c>.
/// </summary>
internal static class JiraRequests
{
    /// <summary>The entity property that marks an issue this tool created. It is not a field, so Planner never reads it.</summary>
    public const string MarkerProperty = "planner.seed";

    public const string ComponentPath = "/rest/api/3/component";
    public const string IssuePath = "/rest/api/3/issue";

    public static string WorklogPath(string issueKey) => $"{IssuePath}/{Uri.EscapeDataString(issueKey)}/worklog";

    public static string TransitionsPath(string issueKey) => $"{IssuePath}/{Uri.EscapeDataString(issueKey)}/transitions";

    public static JsonObject Component(string projectKey, string name) => new() { ["name"] = name, ["project"] = projectKey };

    public static JsonObject Issue(string projectKey, SeedIssue issue, string issueTypeId, IReadOnlyList<string> componentIds)
    {
        var fields = new JsonObject
        {
            ["project"] = new JsonObject { ["key"] = projectKey },
            ["issuetype"] = new JsonObject { ["id"] = issueTypeId },
            ["summary"] = issue.Summary,
        };

        if (Adf(issue.Description) is { } description)
        {
            fields["description"] = description;
        }

        if (componentIds.Count > 0)
        {
            fields["components"] = new JsonArray([.. componentIds.Select(id => new JsonObject { ["id"] = id })]);
        }

        if (issue.Labels.Count > 0)
        {
            fields["labels"] = new JsonArray([.. issue.Labels.Select(label => JsonValue.Create(label))]);
        }

        if (issue.OriginalEstimateMinutes is { } estimate)
        {
            // Minutes only: how long a day or a week is depends on the settings of the site.
            fields["timetracking"] = new JsonObject { ["originalEstimate"] = $"{estimate.ToString(CultureInfo.InvariantCulture)}m" };
        }

        return new JsonObject
        {
            ["fields"] = fields,
            ["properties"] = new JsonArray(new JsonObject
            {
                ["key"] = MarkerProperty,
                ["value"] = new JsonObject { ["source"] = issue.SourceKey },
            }),
        };
    }

    public static JsonObject Worklog(SeedIssue issue)
        => new()
        {
            ["timeSpentSeconds"] = issue.TimeSpentMinutes!.Value * 60,
            ["started"] = issue.WorkStartedAt!.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'+0000'", CultureInfo.InvariantCulture),
        };

    public static JsonObject Transition(string transitionId, string? resolution)
    {
        var body = new JsonObject { ["transition"] = new JsonObject { ["id"] = transitionId } };
        if (resolution is not null)
        {
            body["fields"] = new JsonObject { ["resolution"] = new JsonObject { ["name"] = resolution } };
        }

        return body;
    }

    /// <summary>A plain text as an Atlassian document: a paragraph per line that is not blank; <c>null</c> for no text.</summary>
    public static JsonObject? Adf(string text)
    {
        var paragraphs = text.ReplaceLineEndings("\n")
            .Split('\n')
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => new JsonObject
            {
                ["type"] = "paragraph",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = line.Trim() }),
            })
            .ToArray<JsonNode>();

        return paragraphs.Length == 0
            ? null
            : new JsonObject { ["type"] = "doc", ["version"] = 1, ["content"] = new JsonArray(paragraphs) };
    }
}
