using System.Text.Json;
using System.Text.Json.Serialization;
using Planner.Infrastructure.Trackers.Jira.Text;

namespace Planner.Infrastructure.Trackers.Jira.Api;

// The shapes used to create an issue (plan 15). Checked against the OpenAPI description of Jira Cloud v3 where it says anything
// (docs/jira-smoke.md, "Creating an issue"): the paths, the page of issue types, the component list, {"fields": ...}, the answer
// {id, key} and the error collection. The values inside "fields" (the description gives them no types) were accepted by a live site (2026-11-29).

/// <summary><c>GET issue/createmeta/{project}/issuetypes</c>. The description names the list <c>issueTypes</c> and, a second time, <c>createMetaIssueType</c>.</summary>
internal sealed record JiraIssueTypePage(
    int? StartAt,
    int? MaxResults,
    int? Total,
    List<JiraIssueType>? IssueTypes,
    [property: JsonPropertyName("createMetaIssueType")] List<JiraIssueType>? CreateMetaIssueType);

internal sealed record JiraIssueType(string? Id, string? Name, bool? Subtask);

/// <summary>One component of <c>GET project/{project}/components</c>; the people of a component are not declared and never read.</summary>
internal sealed record JiraComponent(string? Id, string? Name);

internal sealed record JiraCreateIssueBody(JiraCreateFields Fields);

// Two names of fields of Jira are all lower case, unlike what the camelCase policy would write.
internal sealed record JiraCreateFields(
    JiraKeyReference Project,
    [property: JsonPropertyName("issuetype")] JiraIdReference IssueType,
    string Summary,
    AdfDocument? Description,
    IReadOnlyList<JiraIdReference>? Components,
    IReadOnlyList<string>? Labels,
    [property: JsonPropertyName("timetracking")] JiraTimeTracking? TimeTracking);

internal sealed record JiraKeyReference(string Key);

internal sealed record JiraIdReference(string Id);

internal sealed record JiraTimeTracking(string OriginalEstimate);

internal sealed record JiraCreatedIssue(string? Id, string? Key);

/// <summary>What Jira answers to a request it does not accept: general messages and messages by field.</summary>
internal sealed record JiraErrorCollection(List<JsonElement>? ErrorMessages, Dictionary<string, JsonElement>? Errors);
