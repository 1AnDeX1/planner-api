using System.Globalization;
using System.Text.Json.Nodes;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Jira.TestSupport;

/// <summary>
/// The endpoints used to create an issue (plan 15): the issue types of a project, its components and <c>POST issue</c>. The types and
/// components are those of the dataset, plus a sub-task type. A created issue gets the next number of its project and is not added to
/// the dataset. Like Jira, it refuses (400) a request without a known type, summary or component id.
/// </summary>
public sealed partial class JiraDatasetServer
{
    /// <summary>The sub-task type every project of the mock has; the adapter must not offer it.</summary>
    public const string SubtaskTypeName = "Sub-task";

    /// <summary>The most issue types one page of the mock holds, so that the adapter has to follow the pages.</summary>
    public const int IssueTypePageSize = 2;

    private readonly Dictionary<string, int> _lastCreated = new(StringComparer.Ordinal);

    /// <summary>The id the mock gives the component of this name.</summary>
    public static string ComponentId(string name) => "cmp-" + name.ToLowerInvariant().Replace(' ', '-');

    private static List<(string Id, string Name, bool Subtask)> IssueTypesOf(FakeProjectData project)
        => [.. project.AllIssues.Select(issue => issue.IssueType).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select((name, index) => ((1000 + index).ToString(CultureInfo.InvariantCulture), name, false))
            .Append(("1999", SubtaskTypeName, true))];

    private static List<string> ComponentsOf(FakeProjectData project)
        => [.. project.AllIssues.SelectMany(issue => issue.Components).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private WireMock.ResponseMessage CreateRoutes(WireMock.IRequestMessage request, string method, string path)
    {
        if (method == "GET" && IssueTypesPath().Match(path) is { Success: true } types)
        {
            if (Find(types.Groups["key"].Value) is not { } project)
            {
                return NoProject();
            }

            var all = IssueTypesOf(project);
            var startAt = IntQuery(request, "startAt", 0);
            var maxResults = Math.Clamp(IntQuery(request, "maxResults", 50), 1, IssueTypePageSize);
            var page = all.Skip(startAt).Take(maxResults);

            return Json(200, new JsonObject
            {
                ["startAt"] = startAt,
                ["maxResults"] = maxResults,
                ["total"] = all.Count,
                ["issueTypes"] = new JsonArray([.. page.Select(type => (JsonNode)new JsonObject { ["id"] = type.Id, ["name"] = type.Name, ["subtask"] = type.Subtask })]),
            });
        }

        if (method == "GET" && ComponentsPath().Match(path) is { Success: true } components)
        {
            return Find(components.Groups["key"].Value) is { } project
                ? Json(200, new JsonArray([.. ComponentsOf(project).Select(name => (JsonNode)new JsonObject
                {
                    ["id"] = ComponentId(name),
                    ["name"] = name,
                    ["lead"] = JiraDatasetRenderer.User("acc-1", "Olena Kovalenko", isBot: false),
                })]))
                : NoProject();
        }

        return method == "POST" && path == "/rest/api/3/issue" ? CreateIssue(request) : ProjectRoutes(method, path);
    }

    private WireMock.ResponseMessage CreateIssue(WireMock.IRequestMessage request)
    {
        var fields = JsonNode.Parse(request.Body!)!["fields"]!.AsObject();
        if (Find(fields["project"]?["key"]?.GetValue<string>() ?? string.Empty) is not { } project)
        {
            return Refused("project", "A valid project is required.");
        }

        var typeId = fields["issuetype"]?["id"]?.GetValue<string>();
        if (!IssueTypesOf(project).Any(type => type.Id == typeId && !type.Subtask))
        {
            return Refused("issuetype", "Specify a valid issue type.");
        }

        if (string.IsNullOrWhiteSpace(fields["summary"]?.GetValue<string>()))
        {
            return Refused("summary", "You must specify a summary of the issue.");
        }

        var known = ComponentsOf(project).Select(ComponentId).ToHashSet(StringComparer.Ordinal);
        if (fields["components"] is JsonArray wanted && wanted.Any(component => !known.Contains(component!["id"]!.GetValue<string>())))
        {
            return Refused("components", "Component does not exist.");
        }

        if (fields["labels"] is JsonArray labels && labels.Any(label => label!.GetValue<string>().Any(char.IsWhiteSpace)))
        {
            return Refused("labels", "The label contains spaces which is invalid.");
        }

        int number;
        lock (_lastCreated)
        {
            var highest = project.AllIssues.Max(issue => KeyNumber(issue.Key));
            number = Math.Max(highest, _lastCreated.GetValueOrDefault(project.Key)) + 1;
            _lastCreated[project.Key] = number;
        }

        var key = $"{project.Key}-{number.ToString(CultureInfo.InvariantCulture)}";
        return Json(201, new JsonObject
        {
            ["id"] = (5_000_000 + number).ToString(CultureInfo.InvariantCulture),
            ["key"] = key,
            ["self"] = $"{Url}/rest/api/3/issue/{key}",
        });
    }

    private FakeProjectData? Find(string key)
        => _projects.FirstOrDefault(candidate => string.Equals(candidate.Key, Uri.UnescapeDataString(key), StringComparison.Ordinal));

    private static WireMock.ResponseMessage NoProject()
        => Json(404, new JsonObject { ["errorMessages"] = new JsonArray("No project could be found") });

    private static WireMock.ResponseMessage Refused(string field, string message)
        => Json(400, new JsonObject { ["errorMessages"] = new JsonArray(), ["errors"] = new JsonObject { [field] = message } });

    [System.Text.RegularExpressions.GeneratedRegex(@"^/rest/api/3/issue/createmeta/(?<key>[^/]+)/issuetypes$")]
    private static partial System.Text.RegularExpressions.Regex IssueTypesPath();

    [System.Text.RegularExpressions.GeneratedRegex(@"^/rest/api/3/project/(?<key>[^/]+)/components$")]
    private static partial System.Text.RegularExpressions.Regex ComponentsPath();
}
