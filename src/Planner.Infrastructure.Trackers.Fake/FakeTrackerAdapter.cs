using System.Globalization;
using System.Text;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake;

/// <summary>
/// The demo tracker. It answers from an <see cref="IFakeDataSource"/> (by default the generated demo dataset) and never touches the
/// network. A failure scenario is chosen by the host of the connection's address (see docs/trackers.md): <c>rejected.fake.local</c>,
/// <c>forbidden.fake.local</c>, <c>down.fake.local</c>, <c>ratelimited.fake.local</c> fail every call; <c>flaky.fake.local</c> fails
/// the second <see cref="GetIssuesWithHistoryAsync"/> call of this adapter instance; any other host works.
/// </summary>
public sealed class FakeTrackerAdapter : ITrackerAdapter
{
    public const string RejectedHost = "rejected.fake.local";
    public const string ForbiddenHost = "forbidden.fake.local";
    public const string DownHost = "down.fake.local";
    public const string RateLimitedHost = "ratelimited.fake.local";
    public const string FlakyHost = "flaky.fake.local";

    public const string TenantId = "fake-tenant";
    public const string SiteName = "Fake Tracker";

    private const int FlakyFailingCall = 2;

    private readonly IFakeDataSource _source;
    private int _flakyHistoryCalls;

    public FakeTrackerAdapter()
        : this(StandardFakeDataSource.Instance)
    {
    }

    public FakeTrackerAdapter(IFakeDataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public TrackerType Type => TrackerType.Fake;

    public TrackerCapabilities Capabilities { get; } = new(
        CreationSnapshotNative: true,
        HasBulkHistory: true,
        SupportsSprints: true,
        SupportsLinks: false,
        MaxPageSize: 100,
        CanCreateIssues: true,
        SupportsBacklog: true);

    /// <summary>Forgets the calls counted by the <c>flaky.fake.local</c> scenario (for tests that reuse one adapter).</summary>
    public void ResetScenarios() => Interlocked.Exchange(ref _flakyHistoryCalls, 0);

    public Task<Result<ConnectionCheck>> TestConnectionAsync(ConnectionInfo connection, CancellationToken ct)
        => Answer(connection, () => Result.Success(new ConnectionCheck(TenantId, SiteName)), ct);

    public Task<Result<IReadOnlyList<TrackerProject>>> ListProjectsAsync(ConnectionInfo connection, CancellationToken ct)
        => Answer(
            connection,
            () => Result.Success<IReadOnlyList<TrackerProject>>([.. _source.Projects.Select(project => new TrackerProject(project.ExternalId, project.Key, project.Name))]),
            ct);


    public Task<Result<TrackerIdPage>> ListCompletedIssueIdsAsync(
        ConnectionInfo connection, string projectKey, DateTimeOffset? updatedSince, string? pageToken, CancellationToken ct)
        => Answer(
            connection,
            () =>
            {
                if (FindProject(projectKey) is not { } project)
                {
                    return Result.Failure<TrackerIdPage>(TrackerErrors.NotFound());
                }

                if (!TryDecodeOffset(pageToken, out var offset))
                {
                    // Only this adapter issues tokens; one it did not issue is not something the caller can fix by choosing other arguments.
                    return Result.Failure<TrackerIdPage>(TrackerErrors.BadResponse());
                }

                var completed = project.Issues
                    .Where(issue => issue.IsDone && (updatedSince is null || issue.UpdatedAt >= updatedSince))
                    .OrderBy(issue => issue.UpdatedAt)
                    .ThenBy(issue => issue.ExternalId, StringComparer.Ordinal)
                    .Select(issue => issue.ExternalId)
                    .ToList();

                var page = completed.Skip(offset).Take(Capabilities.MaxPageSize).ToList();
                var next = offset + page.Count < completed.Count ? EncodeOffset(offset + page.Count) : null;
                return Result.Success(new TrackerIdPage(page, next));
            },
            ct);

    public Task<Result<IReadOnlyList<TrackerIssue>>> GetIssuesWithHistoryAsync(
        ConnectionInfo connection, string projectKey, IReadOnlyList<string> externalIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(externalIds);

        return Answer(
            connection,
            () =>
            {
                if (FindProject(projectKey) is not { } project)
                {
                    return Result.Failure<IReadOnlyList<TrackerIssue>>(TrackerErrors.NotFound());
                }

                var byId = project.AllIssues.ToDictionary(issue => issue.ExternalId, StringComparer.Ordinal);
                var found = externalIds.Distinct(StringComparer.Ordinal)
                    .Select(id => byId.GetValueOrDefault(id))
                    .OfType<TrackerIssue>()
                    .ToList();
                return Result.Success<IReadOnlyList<TrackerIssue>>(found);
            },
            ct,
            countsAsHistoryCall: true);
    }

    public Task<Result<TrackerIssue?>> GetIssueByKeyAsync(ConnectionInfo connection, string projectKey, string issueKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(issueKey);

        return Answer(
            connection,
            () => FindProject(projectKey) is { } project
                ? Result.Success<TrackerIssue?>(project.AllIssues.FirstOrDefault(issue => string.Equals(issue.Key, issueKey.Trim(), StringComparison.OrdinalIgnoreCase)))
                : Result.Failure<TrackerIssue?>(TrackerErrors.NotFound()),
            ct);
    }

    public Task<Result<IReadOnlyList<TrackerPersonHit>>> FindPersonsAsync(ConnectionInfo connection, string query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);

        return Answer(connection, () => Result.Success(Roster.Find(query)), ct);
    }

    public Task<Result<TrackerBacklogPage>> SearchOpenIssuesAsync(
        ConnectionInfo connection, string projectKey, BacklogQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(query.Limit);

        return Answer(
            connection,
            () => FindProject(projectKey) is { } project
                ? FakeBacklogSearch.Run(project, query with { Limit = Math.Min(query.Limit, Capabilities.MaxPageSize) })
                : Result.Failure<TrackerBacklogPage>(TrackerErrors.NotFound()),
            ct);
    }

    public Uri BuildIssueUrl(ConnectionInfo connection, string projectKey, string issueKey)
        => new($"{connection.BaseUrl.TrimEnd('/')}/browse/{Uri.EscapeDataString(issueKey)}", UriKind.Absolute);

    private FakeProjectData? FindProject(string projectKey)
        => _source.Projects.FirstOrDefault(project => string.Equals(project.Key, projectKey, StringComparison.Ordinal));

    private Task<Result<T>> Answer<T>(ConnectionInfo connection, Func<Result<T>> success, CancellationToken ct, bool countsAsHistoryCall = false)
    {
        ct.ThrowIfCancellationRequested();

        var failure = ScenarioFor(connection.BaseUrl, countsAsHistoryCall);
        return Task.FromResult(failure is null ? success() : Result.Failure<T>(failure));
    }

    private Error? ScenarioFor(string baseUrl, bool countsAsHistoryCall)
    {
        if (FakeScenarios.Failure(baseUrl) is { } failure)
        {
            return failure;
        }

        var flaky = countsAsHistoryCall
                    && string.Equals(new Uri(baseUrl).Host, FlakyHost, StringComparison.OrdinalIgnoreCase)
                    && Interlocked.Increment(ref _flakyHistoryCalls) == FlakyFailingCall;
        return flaky ? TrackerErrors.Unavailable() : null;
    }

    // The page token is the Base64 of the offset of the next id. Opaque to callers.
    private static string EncodeOffset(int offset) => Convert.ToBase64String(Encoding.UTF8.GetBytes(offset.ToString(CultureInfo.InvariantCulture)));

    private static bool TryDecodeOffset(string? token, out int offset)
    {
        offset = 0;
        if (token is null)
        {
            return true;
        }

        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(token));
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out offset);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
