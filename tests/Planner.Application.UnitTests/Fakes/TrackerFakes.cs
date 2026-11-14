using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Projects;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Fakes;

/// <summary>An adapter whose answers are set by the test; remembers what it was asked.</summary>
internal sealed class ScriptedTrackerAdapter(TrackerType type = TrackerType.Jira) : ITrackerAdapter
{
    public TrackerType Type { get; } = type;

    public TrackerCapabilities Capabilities { get; set; } = new(true, true, false, false, 100);

    public Result<ConnectionCheck> CheckResult { get; set; } = new ConnectionCheck("tenant-1", "Acme");

    public Result<IReadOnlyList<TrackerProject>> ProjectsResult { get; set; } = Result.Success<IReadOnlyList<TrackerProject>>(
    [
        new TrackerProject("10001", "DEMO", "Demo Shop"),
        new TrackerProject("10002", "SMALL", "Small Project"),
    ]);

    public Result<IReadOnlyList<TrackerStatus>> StatusesResult { get; set; } = Result.Success<IReadOnlyList<TrackerStatus>>(
    [
        new TrackerStatus("1", "To Do", TrackerCategory.ToDo, 1, true),
        new TrackerStatus("2", "In Progress", TrackerCategory.InProgress, 2, true),
        new TrackerStatus("3", "Code Review", TrackerCategory.InProgress, 3, true),
        new TrackerStatus("4", "QA", TrackerCategory.InProgress, 4, true),
        new TrackerStatus("5", "Blocked", TrackerCategory.InProgress, 5, true),
        new TrackerStatus("6", "Done", TrackerCategory.Done, 6, true),
    ]);

    public List<ConnectionInfo> Seen { get; } = [];

    public Task<Result<ConnectionCheck>> TestConnectionAsync(ConnectionInfo connection, CancellationToken ct)
    {
        Seen.Add(connection);
        return Task.FromResult(CheckResult);
    }

    public Task<Result<IReadOnlyList<TrackerProject>>> ListProjectsAsync(ConnectionInfo connection, CancellationToken ct)
    {
        Seen.Add(connection);
        return Task.FromResult(ProjectsResult);
    }

    public Task<Result<IReadOnlyList<TrackerStatus>>> ListStatusesAsync(ConnectionInfo connection, string projectKey, CancellationToken ct)
    {
        Seen.Add(connection);
        return Task.FromResult(StatusesResult);
    }

    public Result<TrackerIdPage> CompletedIdsResult { get; set; } = new TrackerIdPage([], null);

    public Result<IReadOnlyList<TrackerIssue>> IssuesResult { get; set; } = Result.Success<IReadOnlyList<TrackerIssue>>([]);

    public Task<Result<TrackerIdPage>> ListCompletedIssueIdsAsync(
        ConnectionInfo connection, string projectKey, DateTimeOffset? updatedSince, string? pageToken, CancellationToken ct)
    {
        Seen.Add(connection);
        return Task.FromResult(CompletedIdsResult);
    }

    public Task<Result<IReadOnlyList<TrackerIssue>>> GetIssuesWithHistoryAsync(
        ConnectionInfo connection, string projectKey, IReadOnlyList<string> externalIds, CancellationToken ct)
    {
        Seen.Add(connection);
        return Task.FromResult(IssuesResult);
    }

    public Result<TrackerIssue?> IssueByKeyResult { get; set; } = Result.Success<TrackerIssue?>(null);

    public Result<IReadOnlyList<TrackerPersonHit>> PersonsResult { get; set; } = Result.Success<IReadOnlyList<TrackerPersonHit>>([]);

    /// <summary>The keys asked for with <see cref="GetIssueByKeyAsync"/>, as they arrived.</summary>
    public List<string> KeysAsked { get; } = [];

    /// <summary>The searches asked for with <see cref="FindPersonsAsync"/>, as they arrived.</summary>
    public List<string> PersonQueries { get; } = [];

    public Task<Result<TrackerIssue?>> GetIssueByKeyAsync(ConnectionInfo connection, string projectKey, string issueKey, CancellationToken ct)
    {
        Seen.Add(connection);
        KeysAsked.Add(issueKey);
        return Task.FromResult(IssueByKeyResult);
    }

    public Task<Result<IReadOnlyList<TrackerPersonHit>>> FindPersonsAsync(ConnectionInfo connection, string query, CancellationToken ct)
    {
        Seen.Add(connection);
        PersonQueries.Add(query);
        return Task.FromResult(PersonsResult);
    }

    public Uri BuildIssueUrl(ConnectionInfo connection, string projectKey, string issueKey)
        => new($"{connection.BaseUrl}/browse/{issueKey}");
}

internal sealed class FakeAdapterFactory(params ITrackerAdapter[] adapters) : ITrackerAdapterFactory
{
    public bool IsAvailable(TrackerType type) => adapters.Any(adapter => adapter.Type == type);

    public ITrackerAdapter? Get(TrackerType type) => adapters.FirstOrDefault(adapter => adapter.Type == type);
}

/// <summary>Reversible "protection" that is visibly not the plain text, so a test can tell the two apart.</summary>
internal sealed class FakeSecretProtector : ISecretProtector
{
    public const string Prefix = "protected:";

    public string Protect(string plainText) => Prefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plainText));

    public string Unprotect(string protectedText)
        => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedText[Prefix.Length..]));
}

internal sealed class InMemoryConnectionRepository : ITrackerConnectionRepository
{
    public List<TrackerConnection> Items { get; } = [];

    public List<Guid> ConnectionsWithProjects { get; } = [];

    public Task<TrackerConnection?> GetAsync(Guid id, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(connection => connection.Id == id));

    public Task<bool> ExistsAsync(Guid ownerUserId, TrackerType type, string normalizedBaseUrl, CancellationToken ct)
        => Task.FromResult(Items.Any(connection => connection.OwnerUserId == ownerUserId && connection.Type == type && connection.BaseUrl == normalizedBaseUrl));

    public Task<bool> HasProjectsAsync(Guid connectionId, CancellationToken ct)
        => Task.FromResult(ConnectionsWithProjects.Contains(connectionId));

    public void Add(TrackerConnection connection) => Items.Add(connection);

    public void Remove(TrackerConnection connection) => Items.Remove(connection);
}

internal sealed class InMemoryProjectRepository : IProjectRepository
{
    public List<Project> Items { get; } = [];

    public Task<Project?> GetAsync(Guid id, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(project => project.Id == id));

    public Task<bool> ExistsAsync(Guid connectionId, string externalKey, CancellationToken ct)
        => Task.FromResult(Items.Any(project => project.ConnectionId == connectionId && project.ExternalKey == externalKey));

    public void Add(Project project) => Items.Add(project);

    public void Remove(Project project) => Items.Remove(project);

    /// <summary>Ids passed to <see cref="DeleteWithDataAsync"/>, in call order.</summary>
    public List<Guid> DeletedWithData { get; } = [];

    /// <summary>What <see cref="DeleteWithDataAsync"/> reports as the number of deleted issues.</summary>
    public int DeletedIssueCount { get; set; } = 7;

    /// <summary>Events of the repository and the audit log in the order they happened (set by a test that checks the order).</summary>
    public List<string>? Journal { get; set; }

    public Task<int> DeleteWithDataAsync(Guid projectId, CancellationToken ct)
    {
        DeletedWithData.Add(projectId);
        Journal?.Add("delete");
        Items.RemoveAll(project => project.Id == projectId);
        return Task.FromResult(DeletedIssueCount);
    }
}

internal sealed class FakeConnectionQueries(InMemoryConnectionRepository connections, InMemoryProjectRepository projects) : IConnectionQueries
{
    public Task<IReadOnlyList<ConnectionDto>> ListByOwnerAsync(Guid ownerUserId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<ConnectionDto>>(
            [.. connections.Items.Where(connection => connection.OwnerUserId == ownerUserId).Select(ConnectionDto.From)]);

    public Task<IReadOnlyList<LinkedProjectRef>> ListLinkedProjectsAsync(Guid connectionId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<LinkedProjectRef>>(
            [.. projects.Items.Where(project => project.ConnectionId == connectionId).Select(project => new LinkedProjectRef(project.ExternalId, project.ExternalKey))]);
}

/// <summary>The real rules of <see cref="IProjectAccess"/> over in-memory projects.</summary>
internal sealed class FakeProjectAccess(ICurrentUser currentUser, InMemoryProjectRepository projects) : IProjectAccess
{
    public Task<Result<ProjectMembership>> RequireMemberAsync(Guid projectId, CancellationToken ct) => Require(projectId, false);

    public Task<Result<ProjectMembership>> RequireTeamLeadAsync(Guid projectId, CancellationToken ct) => Require(projectId, true);

    private Task<Result<ProjectMembership>> Require(Guid projectId, bool teamLead)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Task.FromResult<Result<ProjectMembership>>(Error.Unauthorized("auth.unauthorized"));
        }

        var member = projects.Items.FirstOrDefault(project => project.Id == projectId)?.Members.FirstOrDefault(m => m.UserId == userId);
        Result<ProjectMembership> result =
            member is null ? Error.NotFound("project.not_found")
            : teamLead && member.Role != ProjectRole.TeamLead ? Error.Forbidden("project.team_lead_required")
            : new ProjectMembership(projectId, userId, member.Role);
        return Task.FromResult(result);
    }
}

internal sealed class RecordingAuditLog : IAuditLog
{
    public List<AuditRecord> Records { get; } = [];

    /// <summary>When set, every record also adds <c>audit:&lt;action&gt;</c> here (shares a list with the repository to show the order of events).</summary>
    public List<string>? Journal { get; set; }

    public void Record(AuditRecord record)
    {
        Records.Add(record);
        Journal?.Add("audit:" + record.Action);
    }
}

internal sealed class FakeReadinessProvider(int eligible = 0) : IProjectReadinessProvider
{
    public int Eligible { get; set; } = eligible;

    public Task<int> GetEligibleCountAsync(Guid projectId, CancellationToken ct) => Task.FromResult(Eligible);
}

internal sealed class FakeProjectQueries(InMemoryProjectRepository projects, InMemoryConnectionRepository connections) : IProjectQueries
{
    public Task<PagedResult<ProjectRow>> ListForUserAsync(Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var all = projects.Items
            .Where(project => project.Members.Any(member => member.UserId == userId))
            .OrderBy(project => project.Name, StringComparer.Ordinal)
            .Select(project => ProjectRow.From(project, connections.Items.Single(c => c.Id == project.ConnectionId).Type))
            .ToArray();

        return Task.FromResult(new PagedResult<ProjectRow>([.. all.Skip((page - 1) * pageSize).Take(pageSize)], page, pageSize, all.Length));
    }

    public Task<ProjectRow?> GetDetailsAsync(Guid projectId, CancellationToken ct)
    {
        var project = projects.Items.FirstOrDefault(p => p.Id == projectId);
        return Task.FromResult(project is null ? null : ProjectRow.From(project, connections.Items.Single(c => c.Id == project.ConnectionId).Type));
    }

    public Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<ProjectMember>>([.. projects.Items.Single(p => p.Id == projectId).Members]);

    public Task<IReadOnlyList<ProjectStatusDto>> ListStatusesAsync(Guid projectId, CancellationToken ct)
        => Task.FromResult(ProjectStatusDto.FromAll(projects.Items.Single(p => p.Id == projectId).Statuses));

    public Task<ForecastParameters> GetForecastParametersAsync(Guid projectId, CancellationToken ct)
        => Task.FromResult(projects.Items.Single(p => p.Id == projectId).ForecastParameters);
}
