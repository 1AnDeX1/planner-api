using System.Text.Json;
using System.Text.Json.Serialization;

namespace Planner.Infrastructure.Trackers.Jira.Api;

// The shapes of the Jira Cloud REST API v3 answers that the adapter reads (docs/jira-smoke.md lists what is still to be checked against
// a live site). Only what is needed is declared: anything else in an answer is skipped, in particular the names and e-mail addresses of
// people (emailAddress, avatarUrls ...) never become a property of any of these types. The one display name that is declared is the one of
// JiraUser: FindPersonsAsync has to show it to the user who picks an account; it is never stored or logged.

internal sealed record JiraMyself(string? TimeZone);

internal sealed record JiraServerInfo(string? ServerTitle);

internal sealed record JiraTenantInfo(string? CloudId);

internal sealed record JiraProjectPage(bool? IsLast, int? StartAt, int? MaxResults, List<JiraProject>? Values);

/// <summary><c>ProjectTypeKey</c> is <c>software</c>, <c>service_desk</c> or <c>business</c>; only software projects have sprints.</summary>
internal sealed record JiraProject(string? Id, string? Key, string? Name, string? ProjectTypeKey = null);

internal sealed record JiraFieldDefinition(string? Id, string? Name, JiraFieldSchema? Schema);

/// <summary><c>Custom</c> is the type of a custom field, which tells the Sprint and Rank fields of Jira Software from others of the same name.</summary>
internal sealed record JiraFieldSchema(string? Type, string? Custom = null);

internal sealed record JiraSearchResponse(List<JiraSearchIssue>? Issues, string? NextPageToken, bool? IsLast);

internal sealed record JiraSearchIssue(string? Id, JiraSearchFields? Fields);

internal sealed record JiraSearchFields(JsonElement Updated);

/// <summary>The answer of <c>search/jql</c> when the fields of the issues are asked for (the open issues, plan 17).</summary>
internal sealed record JiraIssueSearchResponse(List<JiraIssue>? Issues, string? NextPageToken, bool? IsLast);

internal sealed record JiraBulkFetchResponse(List<JiraIssue>? Issues, List<JsonElement>? IssueErrors);

/// <summary>An issue as <c>issue/bulkfetch</c> returns it. <c>Fields</c> stay raw: the system fields and the Story Points field are read by the mapper.</summary>
internal sealed record JiraIssue(string? Id, string? Key, JsonElement Fields);

internal sealed record JiraChangelogBulkResponse(List<JiraIssueChangelog>? IssueChangeLogs, string? NextPageToken);

internal sealed record JiraIssueChangelog(string? IssueId, List<JiraChangeHistory>? ChangeHistories);

/// <summary>One edit of an issue (what Jira calls a changelog entry). <c>Created</c> is an ISO-8601 text or epoch milliseconds.</summary>
internal sealed record JiraChangeHistory(string? Id, JiraAuthor? Author, JsonElement Created, List<JiraChangeItem>? Items);

/// <summary>Only the account id and its type of the author: neither the display name nor the e-mail address is declared, so neither is read.</summary>
internal sealed record JiraAuthor(string? AccountId, string? AccountType);

internal sealed record JiraChangeItem(
    string? Field,
    string? FieldId,
    string? From,
    [property: JsonPropertyName("fromString")] string? FromText,
    string? To,
    [property: JsonPropertyName("toString")] string? ToText);

/// <summary>The answer of <c>GET issue/{id}/changelog</c> (the fallback for one issue).</summary>
internal sealed record JiraChangelogPage(bool? IsLast, int? StartAt, int? MaxResults, int? Total, List<JiraChangeHistory>? Values);

/// <summary>An entry of <c>user/search</c>; the e-mail address is not declared and never read.</summary>
internal sealed record JiraUser(string? AccountId, string? AccountType, bool? Active, string? DisplayName);
