using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Features.Audit;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Members;
using Planner.Application.Features.Meta;
using Planner.Application.Features.Projects;
using Planner.Application.Features.Sync;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Fakes;

/// <summary>One signed-in user, a scripted Jira-like adapter and in-memory storage: the setting of most tracker and project tests.</summary>
internal sealed class TrackerWorld
{
    public const string JiraUrl = "https://acme.atlassian.net";

    public TrackerWorld(bool authenticated = true)
    {
        UserId = Guid.NewGuid();
        CurrentUser = new FakeCurrentUser(authenticated ? UserId : null);
        Adapters = new FakeAdapterFactory(Adapter);
        Queries = new FakeConnectionQueries(Connections, Projects);
        Access = new FakeProjectAccess(CurrentUser, Projects);
        Infos = new ConnectionInfoFactory(Protector);
        Readiness = new FakeReadinessProvider();
        Dtos = new ProjectDtoFactory(Readiness, Adapters, Options.Create(new ReadinessOptions()));
        ProjectQueries = new FakeProjectQueries(Projects, Connections);
        Dispatcher = new SyncRunDispatcher(Scheduler, SyncRuns, UnitOfWork, Time, NullLogger<SyncRunDispatcher>.Instance);
    }

    public Guid UserId { get; }

    public FakeCurrentUser CurrentUser { get; }

    public ScriptedTrackerAdapter Adapter { get; } = new();

    public FakeAdapterFactory Adapters { get; }

    public InMemoryConnectionRepository Connections { get; } = new();

    public InMemoryProjectRepository Projects { get; } = new();

    public FakeSecretProtector Protector { get; } = new();

    public RecordingAuditLog Audit { get; } = new();

    public FakeIdentityService Identity { get; } = new();

    public FakeAuditQueries AuditQueries { get; } = new();

    public FakeUnitOfWork UnitOfWork { get; } = new();

    public RecordingRecomputeRequester Recompute { get; } = new();

    public InMemorySyncRunRepository SyncRuns { get; } = new();

    public RecordingJobScheduler Scheduler { get; } = new();

    public SyncRunDispatcher Dispatcher { get; }

    public SyncOptions SyncSettings { get; } = new();

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero));

    public FakeConnectionQueries Queries { get; }

    public FakeProjectQueries ProjectQueries { get; }

    public FakeProjectAccess Access { get; }

    public IConnectionInfoFactory Infos { get; }

    public FakeReadinessProvider Readiness { get; }

    public ProjectDtoFactory Dtos { get; }

    /// <summary>A stored connection with API-token credentials; <paramref name="owner"/> defaults to the signed-in user.</summary>
    public TrackerConnection AddConnection(Guid? owner = null, string baseUrl = JiraUrl, string token = "secret-token-123")
    {
        var credentials = ConnectionCredentialsCodec.Serialize(new ApiTokenCredentials("ann@example.com", token));
        var connection = TrackerConnection.Create(
            owner ?? UserId,
            TrackerType.Jira,
            "Acme",
            baseUrl,
            AuthMode.ApiToken,
            Protector.Protect(credentials),
            "tenant-1",
            Time.GetUtcNow());
        Connections.Add(connection);
        return connection;
    }

    /// <summary>A stored project with the standard six statuses; <paramref name="author"/> becomes its team lead.</summary>
    public Project AddProject(TrackerConnection connection, Guid? author = null, string key = "DEMO")
    {
        var project = Project.Create(connection.Id, "10001", key, "Demo Shop", author ?? UserId, Time.GetUtcNow());
        foreach (var status in Adapter.StatusesResult.Value)
        {
            project.UpsertStatus(
                status.ExternalId,
                status.Name,
                status.Category,
                status.Position,
                status.InWorkflow,
                StatusRoleSuggester.Suggest(status.Category, status.Name),
                Time.GetUtcNow());
        }

        Projects.Add(project);
        return project;
    }

    public ProjectStatus Status(Project project, string name) => project.Statuses.Single(status => status.Name == name);

    public CreateConnectionHandler CreateConnection()
        => new(CurrentUser, Adapters, Connections, Protector, Time);

    public TestConnectionHandler TestConnection()
        => new(CurrentUser, Connections, Adapters, Infos, Time);

    public ReplaceCredentialsHandler ReplaceCredentials()
        => new(CurrentUser, Connections, Adapters, Infos, Protector, Time);

    public DeleteConnectionHandler DeleteConnection()
        => new(CurrentUser, Connections);

    public ListConnectionProjectsHandler ListConnectionProjects()
        => new(CurrentUser, Connections, Queries, Adapters, Infos);

    public CreateProjectHandler CreateProject()
        => new(CurrentUser, Connections, Adapters, Infos, Projects, Audit, Dtos, Time);

    public UpdateStatusMappingHandler UpdateStatusMapping()
        => new(Access, Projects, Audit, UnitOfWork, Recompute, Time);

    public UpdateCalendarHandler UpdateCalendar()
        => new(Access, Projects, Connections, Audit, UnitOfWork, Recompute, Dtos, Time);

    public ListMembersHandler ListMembers()
        => new(Access, ProjectQueries, Identity);

    public AddMemberHandler AddMember()
        => new(Access, Projects, Identity, Audit, Time);

    public ChangeMemberRoleHandler ChangeMemberRole()
        => new(Access, Projects, Identity, Audit);

    public RemoveMemberHandler RemoveMember()
        => new(Access, Projects, Audit);

    public UpdateComplexityMappingHandler UpdateComplexityMapping()
        => new(Access, Projects, Audit, UnitOfWork, Recompute, Time);

    public UpdateForecastParametersHandler UpdateForecastParameters()
        => new(Access, Projects, Audit, Time);

    public GetForecastParametersHandler GetForecastParameters(ForecastingOptions? options = null)
        => new(Access, ProjectQueries, Microsoft.Extensions.Options.Options.Create(options ?? new ForecastingOptions()));

    public ListAuditEntriesHandler ListAuditEntries()
        => new(Access, AuditQueries);

    public DeleteProjectHandler DeleteProject()
        => new(Access, ProjectQueries, Projects, SyncRuns, Audit, Microsoft.Extensions.Options.Options.Create(SyncSettings), Time);

    /// <summary>A registered, active user with a team-lead or developer membership added by the signed-in user.</summary>
    public Planner.Application.Abstractions.Security.UserInfo AddUserAsMember(Project project, string email, ProjectRole role, string displayName = "Dan")
    {
        var user = Identity.AddUser(email, "password-123456", displayName);
        project.AddMember(user.Id, role, UserId, Time.GetUtcNow());
        return user;
    }

    public StartSyncHandler StartSync()
        => new(Access, Projects, SyncRuns, Audit, UnitOfWork, Dispatcher, Microsoft.Extensions.Options.Options.Create(SyncSettings), Time);

    public RecomputeRequester RecomputeRequester()
        => new(SyncRuns, UnitOfWork, Dispatcher, CurrentUser, Time);
}
