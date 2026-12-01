using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Application.Abstractions.Trackers;

/// <summary>
/// Read-only access to one kind of tracker. There are no methods that write to the tracker, on purpose: the creation of an issue is a port
/// of its own (<see cref="ITrackerIssueCreator"/>, ADR 0016).
/// Expected failures are returned as <c>tracker.*</c> errors (see <see cref="TrackerErrors"/>), never thrown;
/// cancellation still throws <see cref="OperationCanceledException"/>. Adapters must not log secrets.
/// A new method is added by the plan that needs it, together with its implementation in every adapter and a contract test.
/// </summary>
public interface ITrackerAdapter
{
    TrackerType Type { get; }

    TrackerCapabilities Capabilities { get; }

    Task<Result<ConnectionCheck>> TestConnectionAsync(ConnectionInfo connection, CancellationToken ct);

    Task<Result<IReadOnlyList<TrackerProject>>> ListProjectsAsync(ConnectionInfo connection, CancellationToken ct);

    /// <summary>
    /// The ids of the issues whose <b>current</b> status has the <c>Done</c> category and whose <c>UpdatedAt</c> is not before
    /// <paramref name="updatedSince"/> (when given), in the stable order <c>(UpdatedAt, ExternalId)</c> (ids compared as ordinal strings).
    /// A page holds at most <see cref="TrackerCapabilities.MaxPageSize"/> ids; <paramref name="pageToken"/> is the opaque
    /// <see cref="TrackerIdPage.NextPageToken"/> of the previous page (<c>null</c> for the first). An unknown project is <c>tracker.not_found</c>.
    /// </summary>
    Task<Result<TrackerIdPage>> ListCompletedIssueIdsAsync(
        ConnectionInfo connection, string projectKey, DateTimeOffset? updatedSince, string? pageToken, CancellationToken ct);

    /// <summary>
    /// The issues with the given ids and their whole history, in no particular order. Only issues that exist are returned (a missing id
    /// is skipped); completed and not completed issues alike (the import asks for open ones to notice a reopening). Any number of ids
    /// is accepted: the adapter splits them into batches itself. An unknown project is <c>tracker.not_found</c>.
    /// </summary>
    Task<Result<IReadOnlyList<TrackerIssue>>> GetIssuesWithHistoryAsync(
        ConnectionInfo connection, string projectKey, IReadOnlyList<string> externalIds, CancellationToken ct);

    /// <summary>
    /// One issue of the project with its whole history, by its key (the case of the key does not matter), whether it is completed or not;
    /// <c>Ok(null)</c> when the project has no such issue. An unknown project is <c>tracker.not_found</c>. Plan 10: linking a forecast to an issue
    /// that the import has not seen yet.
    /// </summary>
    Task<Result<TrackerIssue?>> GetIssueByKeyAsync(ConnectionInfo connection, string projectKey, string issueKey, CancellationToken ct);

    /// <summary>
    /// People of the tracker whose name or account id contains <paramref name="query"/> (the case does not matter), at most 20, in a stable order.
    /// A query shorter than 2 characters finds nobody. Used once, to let a user pick their own account; the result is never stored or logged.
    /// </summary>
    Task<Result<IReadOnlyList<TrackerPersonHit>>> FindPersonsAsync(ConnectionInfo connection, string query, CancellationToken ct);

    /// <summary>
    /// The open (not done) issues of the project as they are now, in the order of the backlog (plan 17): <see cref="BacklogQuery.Offset"/> issues
    /// are passed over and at most <see cref="BacklogQuery.Limit"/> returned (never more than <see cref="TrackerCapabilities.MaxPageSize"/>).
    /// <see cref="BacklogQuery.Text"/> keeps the issues whose title holds those words; it is text, never a query of the tracker, and a text
    /// without a letter or digit finds nothing. <see cref="BacklogScope.ActiveSprint"/> keeps the issues of the running sprints, or answers
    /// <c>backlog.sprint_scope_unsupported</c> for a project that has no sprints. An unknown project is <c>tracker.not_found</c>.
    /// </summary>
    Task<Result<TrackerBacklogPage>> SearchOpenIssuesAsync(ConnectionInfo connection, string projectKey, BacklogQuery query, CancellationToken ct);

    Uri BuildIssueUrl(ConnectionInfo connection, string projectKey, string issueKey);
}

/// <summary>A person found in the tracker. <c>DisplayName</c> is for showing only and is never stored.</summary>
public sealed record TrackerPersonHit(string ExternalAccountId, string DisplayName, bool IsBot);

/// <summary>A page of issue ids; <c>NextPageToken == null</c> marks the last page.</summary>
public sealed record TrackerIdPage(IReadOnlyList<string> Ids, string? NextPageToken);

/// <summary>
/// <c>SupportsBacklog</c>: the open issues can be searched (<see cref="ITrackerAdapter.SearchOpenIssuesAsync"/>). <c>SupportsSprints</c>: that
/// search can be limited to the running sprints, for the projects that have sprints (a single project may still answer that it has none);
/// true only together with <c>SupportsBacklog</c>. <c>SupportsLinks</c> may be true only when the port has the matching methods (none yet).
/// <c>CanCreateIssues</c> is true exactly when an <see cref="ITrackerIssueCreator"/> of the same type is registered with the adapter.
/// </summary>
public sealed record TrackerCapabilities(
    bool CreationSnapshotNative,
    bool HasBulkHistory,
    bool SupportsSprints,
    bool SupportsLinks,
    int MaxPageSize,
    bool CanCreateIssues = false,
    bool SupportsBacklog = false);

/// <summary>What a successful check reports about the tenant. Carries no data about people.</summary>
public sealed record ConnectionCheck(string? ExternalTenantId, string? SiteName);

public sealed record TrackerProject(string ExternalId, string Key, string Name);

public interface ITrackerAdapterFactory
{
    bool IsAvailable(TrackerType type);

    ITrackerAdapter? Get(TrackerType type);
}
