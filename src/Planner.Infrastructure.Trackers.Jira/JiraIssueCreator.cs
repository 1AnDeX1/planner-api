using System.Globalization;
using System.Text;
using System.Text.Json;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Http;
using Planner.Infrastructure.Trackers.Jira.Text;

namespace Planner.Infrastructure.Trackers.Jira;

/// <summary>
/// Creates an issue in Jira Cloud (plan 15, ADR 0016): the issue types of the project, its components, then <c>POST /rest/api/3/issue</c>.
/// <b>The only request of Planner that changes something in a tracker.</b> It goes through a client of its own that never repeats a request
/// and follows no redirect; once it has left it is not cancelled, only limited in time. Nothing of the issue, and nothing Jira says about
/// it, is logged.
/// </summary>
internal sealed class JiraIssueCreator : ITrackerIssueCreator
{
    private const string IssuePath = "/rest/api/3/issue";
    private const int PageSizeOfTypes = 50;
    private const int MaxPages = 100;

    private readonly JiraHttpClient _http;

    public JiraIssueCreator(JiraHttpClient http)
    {
        _http = http;
    }

    public TrackerType Type => TrackerType.Jira;

    public async Task<Result<CreatedIssue>> CreateIssueAsync(ConnectionInfo connection, CreateIssueRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        // The two reading steps: whatever goes wrong here, nothing was created.
        var type = await FindIssueTypeAsync(connection, request.ProjectKey, request.IssueTypeName.Trim(), ct).ConfigureAwait(false);
        if (type.IsFailure)
        {
            return Result.Failure<CreatedIssue>(TrackerErrors.BeforeSending(type.Error!));
        }

        var components = await MatchComponentsAsync(connection, request.ProjectKey, request.Components, ct).ConfigureAwait(false);
        if (components.IsFailure)
        {
            return Result.Failure<CreatedIssue>(TrackerErrors.BeforeSending(components.Error!));
        }

        var (labels, sanitized) = TrackerLabels.Sanitize(request.Labels);
        var (componentIds, skipped) = components.Value;

        var fields = new JiraCreateFields(
            new JiraKeyReference(request.ProjectKey),
            new JiraIdReference(type.Value),
            request.Summary,
            PlainTextToAdf.Convert(request.Description),
            componentIds.Count == 0 ? null : [.. componentIds.Select(id => new JiraIdReference(id))],
            labels.Count == 0 ? null : labels,
            request.OriginalEstimateMinutes is > 0 and var minutes ? new JiraTimeTracking(Duration(minutes)) : null);

        // The caller can call the request off until it is sent (while it waits for its slot too); from then on the issue may exist.
        var answer = await _http.PostOnceAsync<JiraCreatedIssue>(connection, IssuePath, new JiraCreateIssueBody(fields), ct).ConfigureAwait(false);

        var estimateSkipped = false;
        if (answer.Rejection is { } first && fields.TimeTracking is not null && IsAboutTimeTracking(first))
        {
            // A refusal means nothing was created, so the issue may be sent again, without the field that is not taken. The caller's
            // cancellation no longer counts: the first request has left.
            estimateSkipped = true;
            answer = await _http.PostOnceAsync<JiraCreatedIssue>(
                connection, IssuePath, new JiraCreateIssueBody(fields with { TimeTracking = null }), CancellationToken.None).ConfigureAwait(false);
        }

        if (answer.Rejection is { } rejection)
        {
            return TrackerErrors.ValidationFailed(Messages(rejection, connection));
        }

        if (answer.Result.IsFailure)
        {
            return Result.Failure<CreatedIssue>(answer.Result.Error!);
        }

        if (string.IsNullOrWhiteSpace(answer.Result.Value.Key))
        {
            return TrackerErrors.BadResponse();
        }

        var key = answer.Result.Value.Key.Trim();
        var url = new Uri($"{connection.BaseUrl.TrimEnd('/')}/browse/{Uri.EscapeDataString(key)}", UriKind.Absolute);
        return new CreatedIssue(key, url, skipped, sanitized, estimateSkipped);
    }

    /// <summary>"1h 30m". Hours and minutes only: how long a day or a week is depends on the settings of the site.</summary>
    internal static string Duration(int minutes)
    {
        var hours = minutes / 60;
        var rest = minutes % 60;
        var text = new StringBuilder();
        if (hours > 0)
        {
            text.Append(hours.ToString(CultureInfo.InvariantCulture)).Append('h');
        }

        if (rest > 0 || hours == 0)
        {
            if (hours > 0)
            {
                text.Append(' ');
            }

            text.Append(rest.ToString(CultureInfo.InvariantCulture)).Append('m');
        }

        return text.ToString();
    }

    private async Task<Result<string>> FindIssueTypeAsync(ConnectionInfo connection, string projectKey, string name, CancellationToken ct)
    {
        var types = new List<JiraIssueType>();
        var startAt = 0;

        for (var page = 0; page < MaxPages; page++)
        {
            var path = $"/rest/api/3/issue/createmeta/{Uri.EscapeDataString(projectKey)}/issuetypes?startAt={startAt.ToString(CultureInfo.InvariantCulture)}&maxResults={PageSizeOfTypes.ToString(CultureInfo.InvariantCulture)}";
            var response = await _http.GetAsync<JiraIssueTypePage>(connection, path, authenticated: true, ct).ConfigureAwait(false);
            if (response.IsFailure)
            {
                return Result.Failure<string>(response.Error!);
            }

            if ((response.Value.IssueTypes ?? response.Value.CreateMetaIssueType) is not { } values)
            {
                return TrackerErrors.BadResponse();
            }

            types.AddRange(values);
            startAt += values.Count;

            var last = response.Value.Total is { } total ? startAt >= total : values.Count < (response.Value.MaxResults ?? PageSizeOfTypes);
            if (last || values.Count == 0)
            {
                return Pick(types, name);
            }
        }

        return TrackerErrors.BadResponse();
    }

    private static Result<string> Pick(List<JiraIssueType> types, string name)
    {
        // TODO(verify): a user without the permission "Create issues" is expected to be answered 403 or an empty list; every project has
        // issue types, so none at all can only mean the former.
        if (types.Count == 0)
        {
            return TrackerErrors.PermissionDenied();
        }

        // A sub-task needs a parent, which Planner does not know.
        var offered = types.Where(type => type.Subtask != true && !string.IsNullOrWhiteSpace(type.Id) && !string.IsNullOrWhiteSpace(type.Name)).ToList();
        var found = offered.FirstOrDefault(type => string.Equals(type.Name!.Trim(), name, StringComparison.OrdinalIgnoreCase));

        return found is null
            ? TrackerErrors.IssueTypeNotFound(offered.Select(type => type.Name!.Trim()))
            : found.Id!;
    }

    private async Task<Result<(IReadOnlyList<string> Ids, IReadOnlyList<string> Skipped)>> MatchComponentsAsync(
        ConnectionInfo connection, string projectKey, IReadOnlyList<string> requested, CancellationToken ct)
    {
        if (requested.Count == 0)
        {
            return Result.Success<(IReadOnlyList<string>, IReadOnlyList<string>)>(([], []));
        }

        var response = await _http.GetAsync<List<JiraComponent>>(
            connection, $"/rest/api/3/project/{Uri.EscapeDataString(projectKey)}/components", authenticated: true, ct).ConfigureAwait(false);
        if (response.IsFailure)
        {
            return Result.Failure<(IReadOnlyList<string>, IReadOnlyList<string>)>(response.Error!);
        }

        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var component in response.Value)
        {
            if (!string.IsNullOrWhiteSpace(component.Id) && !string.IsNullOrWhiteSpace(component.Name))
            {
                byName.TryAdd(component.Name.Trim(), component.Id);
            }
        }

        var ids = new List<string>();
        var skipped = new List<string>();
        foreach (var name in requested)
        {
            if (!byName.TryGetValue(name.Trim(), out var id))
            {
                skipped.Add(name);
            }
            else if (!ids.Contains(id, StringComparer.Ordinal))
            {
                ids.Add(id);
            }
        }

        return Result.Success<(IReadOnlyList<string>, IReadOnlyList<string>)>((ids, skipped));
    }

    // TODO(verify): the key under which Jira refuses the estimate when time tracking is off or the field is not on the create screen
    // ("Field 'timetracking' cannot be set. It is not on the appropriate screen, or unknown." is what users report).
    private static bool IsAboutTimeTracking(JiraErrorCollection rejection)
        => rejection.Errors?.Keys.Any(field => field.StartsWith("timetracking", StringComparison.OrdinalIgnoreCase)
                                               || field.StartsWith("timeoriginalestimate", StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>The messages of Jira, the general ones first, without the credentials should Jira ever quote them.</summary>
    private static List<string> Messages(JiraErrorCollection rejection, ConnectionInfo connection)
    {
        var general = (rejection.ErrorMessages ?? []).Select(Text);
        var byField = (rejection.Errors ?? [])
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => Text(pair.Value) is { Length: > 0 } message ? $"{pair.Key}: {message}" : string.Empty);

        return general.Concat(byField).Select(message => Redact(message, connection)).ToList();
    }

    private static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static string Redact(string message, ConnectionInfo connection)
    {
        if (connection.Credentials is not ApiTokenCredentials credentials)
        {
            return message;
        }

        var header = System.Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credentials.Email}:{credentials.Token}"));
        foreach (var secret in new[] { header, credentials.Token, credentials.Email })
        {
            if (!string.IsNullOrEmpty(secret))
            {
                message = message.Replace(secret, "***", StringComparison.OrdinalIgnoreCase);
            }
        }

        return message;
    }
}
