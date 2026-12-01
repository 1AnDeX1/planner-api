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
internal sealed class ScriptedTrackerAdapter : ITrackerAdapter
{
    public ScriptedTrackerAdapter(TrackerType type = TrackerType.Jira)
    {
        Type = type;
    }

    public TrackerType Type { get; }

    public TrackerCapabilities Capabilities { get; set; } = new(true, true, false, false, 100);

    public Result<ConnectionCheck> CheckResult { get; set; } = new ConnectionCheck("tenant-1", "Acme");

    public Result<IReadOnlyList<TrackerProject>> ProjectsResult { get; set; } = Result.Success<IReadOnlyList<TrackerProject>>(
    [
        new TrackerProject("10001", "DEMO", "Demo Shop"),
        new TrackerProject("10002", "SMALL", "Small Project"),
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
        return Task.FromResult(IssueByKey?.Invoke(issueKey) ?? IssueByKeyResult);
    }

    public Task<Result<IReadOnlyList<TrackerPersonHit>>> FindPersonsAsync(ConnectionInfo connection, string query, CancellationToken ct)
    {
        Seen.Add(connection);
        PersonQueries.Add(query);
        return Task.FromResult(PersonsResult);
    }

    /// <summary>When set, the answer of <see cref="GetIssueByKeyAsync"/> depends on the key asked for.</summary>
    public Func<string, Result<TrackerIssue?>>? IssueByKey { get; set; }

    public Result<TrackerBacklogPage> BacklogResult { get; set; } = new TrackerBacklogPage([], false);

    /// <summary>The searches of the open issues, as they arrived.</summary>
    public List<(string ProjectKey, BacklogQuery Query)> BacklogQueries { get; } = [];

    public Task<Result<TrackerBacklogPage>> SearchOpenIssuesAsync(
        ConnectionInfo connection, string projectKey, BacklogQuery query, CancellationToken ct)
    {
        Seen.Add(connection);
        BacklogQueries.Add((projectKey, query));
        return Task.FromResult(BacklogResult);
    }

    public Uri BuildIssueUrl(ConnectionInfo connection, string projectKey, string issueKey)
        => new($"{connection.BaseUrl}/browse/{issueKey}");
}

internal sealed class FakeAdapterFactory : ITrackerAdapterFactory
{
    private readonly ITrackerAdapter[] _adapters;

    public FakeAdapterFactory(params ITrackerAdapter[] adapters)
    {
        _adapters = adapters;
    }

    public bool IsAvailable(TrackerType type) => _adapters.Any(adapter => adapter.Type == type);

    public ITrackerAdapter? Get(TrackerType type) => _adapters.FirstOrDefault(adapter => adapter.Type == type);
}

/// <summary>Reversible "protection" that is visibly not the plain text, so a test can tell the two apart.</summary>
internal sealed class FakeSecretProtector : ISecretProtector
{
    public const string Prefix = "protected:";

    public string Protect(string plainText) => Prefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plainText));

    public string Unprotect(string protectedText)
        => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(protectedText[Prefix.Length..]));
}

/// <summary>What Data Protection does with a payload that its current keys cannot open.</summary>
internal sealed class LostKeysProtector : ISecretProtector
{
    public string Protect(string plainText) => plainText;

    public string Unprotect(string protectedText)
        => throw new System.Security.Cryptography.CryptographicException("The key {guid} was not found in the key ring.");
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

    // The in-memory aggregate is the only copy: there is nothing newer to read.
    public Task ReloadAsync(Project project, CancellationToken ct) => Task.CompletedTask;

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

internal sealed class FakeConnectionQueries : IConnectionQueries
{
    private readonly InMemoryConnectionRepository _connections;
    private readonly InMemoryProjectRepository _projects;

    public FakeConnectionQueries(InMemoryConnectionRepository connections, InMemoryProjectRepository projects)
    {
        _connections = connections;
        _projects = projects;
    }

    public Task<IReadOnlyList<ConnectionDto>> ListByOwnerAsync(Guid ownerUserId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<ConnectionDto>>(
            [.. _connections.Items.Where(connection => connection.OwnerUserId == ownerUserId).Select(connection => ConnectionDto.From(connection, canCreateIssues: false))]);

    public Task<IReadOnlyList<LinkedProjectRef>> ListLinkedProjectsAsync(Guid connectionId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<LinkedProjectRef>>(
            [.. _projects.Items.Where(project => project.ConnectionId == connectionId).Select(project => new LinkedProjectRef(project.ExternalId, project.ExternalKey))]);
}

/// <summary>The real rules of <see cref="IProjectAccess"/> over in-memory projects.</summary>
internal sealed class FakeProjectAccess : IProjectAccess
{
    private readonly ICurrentUser _currentUser;
    private readonly InMemoryProjectRepository _projects;

    public FakeProjectAccess(ICurrentUser currentUser, InMemoryProjectRepository projects)
    {
        _currentUser = currentUser;
        _projects = projects;
    }

    public Task<Result<ProjectMembership>> RequireMemberAsync(Guid projectId, CancellationToken ct) => Require(projectId, false);

    public Task<Result<ProjectMembership>> RequireTeamLeadAsync(Guid projectId, CancellationToken ct) => Require(projectId, true);

    private Task<Result<ProjectMembership>> Require(Guid projectId, bool teamLead)
    {
        if (_currentUser.UserId is not { } userId)
        {
            return Task.FromResult<Result<ProjectMembership>>(Error.Unauthorized("auth.unauthorized"));
        }

        var member = _projects.Items.FirstOrDefault(project => project.Id == projectId)?.Members.FirstOrDefault(m => m.UserId == userId);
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

internal sealed class FakeReadinessProvider : IProjectReadinessProvider
{
    public FakeReadinessProvider(int eligible = 0)
    {
        Eligible = eligible;
    }

    public int Eligible { get; set; }

    public Task<EligibleBySource> GetEligibleAsync(Guid projectId, CancellationToken ct) => Task.FromResult(new EligibleBySource(Eligible, 0));
}

internal sealed class FakeProjectQueries : IProjectQueries
{
    private readonly InMemoryProjectRepository _projects;
    private readonly InMemoryConnectionRepository _connections;

    public FakeProjectQueries(InMemoryProjectRepository projects, InMemoryConnectionRepository connections)
    {
        _projects = projects;
        _connections = connections;
    }

    public Task<PagedResult<ProjectRow>> ListForUserAsync(Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var all = _projects.Items
            .Where(project => project.Members.Any(member => member.UserId == userId))
            .OrderBy(project => project.Name, StringComparer.Ordinal)
            .Select(Row)
            .ToArray();

        return Task.FromResult(new PagedResult<ProjectRow>([.. all.Skip((page - 1) * pageSize).Take(pageSize)], page, pageSize, all.Length));
    }

    public Task<ProjectRow?> GetDetailsAsync(Guid projectId, CancellationToken ct)
    {
        var project = _projects.Items.FirstOrDefault(p => p.Id == projectId);
        return Task.FromResult(project is null ? null : Row(project));
    }

    private ProjectRow Row(Project project)
    {
        var connection = _connections.Items.Single(c => c.Id == project.ConnectionId);
        return ProjectRow.From(project, connection.Type, connection.AllowIssueCreation);
    }

    public Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<ProjectMember>>([.. _projects.Items.Single(p => p.Id == projectId).Members]);


    public Task<ForecastParameters> GetForecastParametersAsync(Guid projectId, CancellationToken ct)
        => Task.FromResult(_projects.Items.Single(p => p.Id == projectId).ForecastParameters);
}
