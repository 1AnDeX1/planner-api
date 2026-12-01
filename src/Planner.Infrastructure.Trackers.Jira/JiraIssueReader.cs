using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;
using Planner.Infrastructure.Trackers.Jira.Http;
using Planner.Infrastructure.Trackers.Jira.Mapping;

namespace Planner.Infrastructure.Trackers.Jira;

/// <summary>
/// Reads issues with their whole history (plan 08, 8.5): the current state with <c>issue/bulkfetch</c>, the history with
/// <c>changelog/bulkfetch</c> (never <c>expand=changelog</c>: that history is cut off), and builds the normalized issues.
/// </summary>
internal sealed partial class JiraIssueReader
{
    private const string BulkFetchPath = "/rest/api/3/issue/bulkfetch";
    private const string ChangelogBulkFetchPath = "/rest/api/3/changelog/bulkfetch";
    private const string FieldsPath = "/rest/api/3/field";
    private const int FallbackPageSize = 100;

    // A paging that has not ended after this many pages is a loop of the server, not a long history.
    private const int MaxPages = 10_000;

    private readonly JiraHttpClient _http;
    private readonly JiraSiteCache _cache;
    private readonly IOptions<JiraOptions> _options;
    private readonly ILogger<JiraIssueReader> _logger;

    public JiraIssueReader(
        JiraHttpClient http,
        JiraSiteCache cache,
        IOptions<JiraOptions> options,
        ILogger<JiraIssueReader> logger)
    {
        _http = http;
        _cache = cache;
        _options = options;
        _logger = logger;
    }

    /// <summary>The Story Points fields of the site: the configured one, else those found by name (cached for six hours); empty if the site has none.</summary>
    public async Task<Result<IReadOnlyList<StoryPointsField>>> ResolveStoryPointsAsync(ConnectionInfo connection, CancellationToken ct)
    {
        if (_cache.TryGetStoryPoints(connection, out var cached))
        {
            return Result.Success(cached!);
        }

        var configured = _options.Value.StoryPointsFieldId;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var overridden = JiraFieldResolver.Resolve([], configured, _logger);
            _cache.SetStoryPoints(connection, overridden);
            return Result.Success(overridden);
        }

        var fields = await _http.GetAsync<List<JiraFieldDefinition>>(connection, FieldsPath, authenticated: true, ct).ConfigureAwait(false);
        if (fields.IsFailure)
        {
            return Result.Failure<IReadOnlyList<StoryPointsField>>(fields.Error!);
        }

        var resolved = JiraFieldResolver.Resolve(fields.Value, null, _logger);
        _cache.SetStoryPoints(connection, resolved);
        return Result.Success(resolved);
    }

    /// <summary>
    /// The issues with the given ids or keys and their history, in no particular order; an issue Jira does not return is skipped. Any number
    /// of ids is accepted, they are asked for in batches.
    /// </summary>
    public async Task<Result<IReadOnlyList<TrackerIssue>>> LoadAsync(ConnectionInfo connection, IReadOnlyList<string> idsOrKeys, CancellationToken ct)
    {
        var wanted = idsOrKeys.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
        {
            return Result.Success<IReadOnlyList<TrackerIssue>>([]);
        }

        var field = await ResolveStoryPointsAsync(connection, ct).ConfigureAwait(false);
        if (field.IsFailure)
        {
            return Result.Failure<IReadOnlyList<TrackerIssue>>(field.Error!);
        }

        var storyPoints = field.Value;
        var loaded = new List<(JiraIssue Issue, NormalizedChangelog Changelog, StoryPointsField? StoryPoints)>();

        foreach (var batch in wanted.Chunk(_options.Value.IssueBatchSize))
        {
            var issues = await FetchIssuesAsync(connection, batch, storyPoints, ct).ConfigureAwait(false);
            if (issues.IsFailure)
            {
                return Result.Failure<IReadOnlyList<TrackerIssue>>(issues.Error!);
            }

            if (issues.Value.Count == 0)
            {
                continue;
            }

            var histories = await FetchHistoriesAsync(connection, [.. issues.Value.Select(issue => issue.Id!)], storyPoints, ct).ConfigureAwait(false);
            if (histories.IsFailure)
            {
                return Result.Failure<IReadOnlyList<TrackerIssue>>(histories.Error!);
            }

            foreach (var issue in issues.Value)
            {
                var raw = histories.Value.GetValueOrDefault(issue.Id!) ?? [];
                var own = JiraStoryPointsChoice.Choose(storyPoints, issue.Fields, raw);
                var normalized = JiraChangelogNormalizer.Normalize(raw, new NormalizationContext(own, JiraIssueMapper.ComponentsOf(issue.Fields)));
                loaded.Add((issue, normalized, own));
            }
        }

        // An account that is an app anywhere in this request is a bot wherever it is only an assignee.
        var knownApps = loaded.SelectMany(item => item.Changelog.AppAccountIds).ToHashSet(StringComparer.Ordinal);
        var result = new List<TrackerIssue>(loaded.Count);

        foreach (var (issue, changelog, own) in loaded)
        {
            if (JiraIssueMapper.Map(issue, changelog, own, knownApps) is not { } mapped)
            {
                return TrackerErrors.BadResponse();
            }

            result.Add(mapped);
        }

        return result;
    }

    /// <summary>
    /// One <c>issue/bulkfetch</c>. Jira lists in <c>issueErrors</c> the issues it could not return because of a retriable error or a limit of the
    /// payload (an issue that does not exist or cannot be seen is simply absent), so the ones named there are asked for once more; those that still
    /// fail are skipped and counted in the log.
    /// </summary>
    private async Task<Result<List<JiraIssue>>> FetchIssuesAsync(ConnectionInfo connection, string[] batch, IReadOnlyList<StoryPointsField> storyPoints, CancellationToken ct)
    {
        var first = await BulkFetchAsync(connection, batch, storyPoints, ct).ConfigureAwait(false);
        if (first.IsFailure)
        {
            return Result.Failure<List<JiraIssue>>(first.Error!);
        }

        var issues = (first.Value.Issues ?? []).Where(issue => !string.IsNullOrWhiteSpace(issue.Id)).ToList();
        var failedIds = ErrorIds(first.Value.IssueErrors);

        if (failedIds.Count > 0)
        {
            var retry = await BulkFetchAsync(connection, [.. failedIds], storyPoints, ct).ConfigureAwait(false);
            if (retry.IsFailure)
            {
                return Result.Failure<List<JiraIssue>>(retry.Error!);
            }

            issues.AddRange((retry.Value.Issues ?? []).Where(issue => !string.IsNullOrWhiteSpace(issue.Id)));
            var stillFailing = ErrorIds(retry.Value.IssueErrors).Count;
            if (stillFailing > 0)
            {
                LogSkippedIssues(_logger, stillFailing);
            }
        }
        else if (first.Value.IssueErrors is { Count: > 0 } unnamed)
        {
            LogSkippedIssues(_logger, unnamed.Count);
        }

        return issues.DistinctBy(issue => issue.Id, StringComparer.Ordinal).ToList();
    }

    private Task<Result<JiraBulkFetchResponse>> BulkFetchAsync(ConnectionInfo connection, string[] idsOrKeys, IReadOnlyList<StoryPointsField> storyPoints, CancellationToken ct)
        => _http.PostAsync<JiraBulkFetchResponse>(
            connection,
            BulkFetchPath,
            new { issueIdsOrKeys = idsOrKeys, fields = JiraFieldMap.IssueFields(storyPoints) },
            ct);

    /// <summary>The edits of the issues, by issue id. An issue with no edits has no entry (or an empty one) and simply has no history.</summary>
    private async Task<Result<Dictionary<string, List<JiraChangeHistory>>>> FetchHistoriesAsync(
        ConnectionInfo connection, string[] issueIds, IReadOnlyList<StoryPointsField> storyPoints, CancellationToken ct)
    {
        var histories = new Dictionary<string, List<JiraChangeHistory>>(StringComparer.Ordinal);
        var fieldIds = JiraFieldMap.ChangelogFieldIds(storyPoints);
        string? token = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var page = 0; page < MaxPages; page++)
        {
            var response = await _http.PostAsync<JiraChangelogBulkResponse>(
                connection,
                ChangelogBulkFetchPath,
                new { issueIdsOrKeys = issueIds, fieldIds, nextPageToken = token },
                ct).ConfigureAwait(false);

            if (response.IsFailure)
            {
                // The endpoint is experimental and some sites answered 404 for it: the history is then read issue by issue.
                return response.Error!.Code == TrackerErrors.NotFoundCode && page == 0
                    ? await FetchHistoriesOneByOneAsync(connection, issueIds, ct).ConfigureAwait(false)
                    : Result.Failure<Dictionary<string, List<JiraChangeHistory>>>(response.Error!);
            }

            foreach (var changelog in response.Value.IssueChangeLogs ?? [])
            {
                if (string.IsNullOrWhiteSpace(changelog.IssueId))
                {
                    continue;
                }

                if (!histories.TryGetValue(changelog.IssueId, out var list))
                {
                    histories[changelog.IssueId] = list = [];
                }

                list.AddRange(changelog.ChangeHistories ?? []);
            }

            token = response.Value.NextPageToken;
            if (string.IsNullOrWhiteSpace(token))
            {
                return histories;
            }

            if (!seen.Add(token))
            {
                // The same token again would loop for ever.
                return TrackerErrors.BadResponse();
            }
        }

        return TrackerErrors.BadResponse();
    }

    /// <summary>The fallback: <c>GET issue/{id}/changelog</c> with <c>startAt</c> until <c>isLast</c>. An issue that has gone has no history.</summary>
    private async Task<Result<Dictionary<string, List<JiraChangeHistory>>>> FetchHistoriesOneByOneAsync(
        ConnectionInfo connection, string[] issueIds, CancellationToken ct)
    {
        var histories = new Dictionary<string, List<JiraChangeHistory>>(StringComparer.Ordinal);

        foreach (var issueId in issueIds)
        {
            var list = new List<JiraChangeHistory>();
            var startAt = 0;

            for (var page = 0; page < MaxPages; page++)
            {
                var path = $"/rest/api/3/issue/{Uri.EscapeDataString(issueId)}/changelog?startAt={startAt.ToString(CultureInfo.InvariantCulture)}&maxResults={FallbackPageSize.ToString(CultureInfo.InvariantCulture)}";
                var response = await _http.GetAsync<JiraChangelogPage>(connection, path, authenticated: true, ct).ConfigureAwait(false);

                if (response.IsFailure)
                {
                    if (response.Error!.Code == TrackerErrors.NotFoundCode)
                    {
                        break;
                    }

                    return Result.Failure<Dictionary<string, List<JiraChangeHistory>>>(response.Error!);
                }

                var values = response.Value.Values ?? [];
                list.AddRange(values);

                var total = response.Value.Total;
                if (response.Value.IsLast == true || values.Count == 0 || (total is not null && startAt + values.Count >= total))
                {
                    break;
                }

                startAt += values.Count;
            }

            histories[issueId] = list;
        }

        return histories;
    }

    /// <summary>The ids that an <c>issueErrors</c> list names (<b>verify</b> the exact shape of an entry: the key is looked for in the usual spellings).</summary>
    private static List<string> ErrorIds(List<JsonElement>? errors)
    {
        var ids = new List<string>();
        foreach (var error in errors ?? [])
        {
            if (error.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var name in new[] { "issueId", "issueIdOrKey", "id" })
            {
                if (error.TryGetProperty(name, out var value))
                {
                    var text = value.ValueKind switch
                    {
                        JsonValueKind.String => value.GetString(),
                        JsonValueKind.Number => value.GetRawText(),
                        _ => null,
                    };
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        ids.Add(text.Trim());
                    }

                    break;
                }
            }
        }

        return ids.Distinct(StringComparer.Ordinal).ToList();
    }

    [LoggerMessage(EventId = 4102, Level = LogLevel.Warning, Message = "jira.issue_errors: {Count} issues could not be fetched and are skipped")]
    private static partial void LogSkippedIssues(ILogger logger, int count);
}
