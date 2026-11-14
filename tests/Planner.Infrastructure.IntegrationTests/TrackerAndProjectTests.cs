using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Queries;
using Planner.Infrastructure.Persistence.Repositories;
using Planner.Infrastructure.Trackers;
using Planner.Infrastructure.Trackers.Fake;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class TrackerAndProjectTests(PostgresFixture postgres) : IDisposable
{
    // Every test has its own database and so its own connection pool; releasing them keeps the server under max_connections.
    public void Dispose()
    {
        Npgsql.NpgsqlConnection.ClearAllPools();
        GC.SuppressFinalize(this);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UnitOfWork NewUnitOfWork(AppDbContext db) => new(db, NullLogger<UnitOfWork>.Instance);

    private static Project NewProject(Guid connectionId, Guid authorId, string key, string name, string externalId)
        => Project.Create(connectionId, externalId, key, name, authorId, TestData.Now);

    private static void AddStandardStatuses(Project project)
    {
        (string Id, string Name, TrackerCategory Category, int? Position)[] statuses =
        [
            ("6", "Done", TrackerCategory.Done, 6),
            ("9", "Legacy", TrackerCategory.InProgress, null),
            ("1", "To Do", TrackerCategory.ToDo, 1),
            ("3", "Code Review", TrackerCategory.InProgress, 3),
            ("2", "In Progress", TrackerCategory.InProgress, 2),
        ];
        foreach (var (id, name, category, position) in statuses)
        {
            project.UpsertStatus(id, name, category, position, position is not null, StatusRoleSuggester.Suggest(category, name), TestData.Now);
        }
    }

    // ---- ConnectionQueries

    [DockerFact]
    public async Task ConnectionQueries_ListByOwner_ReturnsOnlyOwnConnectionsByName_WithoutCredentials()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var alice = await TestData.AddUserAsync(db);
        var bob = await TestData.AddUserAsync(db);
        db.TrackerConnections.AddRange(
            TrackerConnection.Create(alice, TrackerType.Jira, "Zeta", "https://zeta.atlassian.net", AuthMode.ApiToken, "protected-zeta", "c1", TestData.Now),
            TrackerConnection.Create(alice, TrackerType.Fake, "Alpha", "https://alpha.fake.local", AuthMode.None, "protected-alpha", null, TestData.Now),
            TrackerConnection.Create(bob, TrackerType.Jira, "Bob's", "https://bob.atlassian.net", AuthMode.ApiToken, "protected-bob", "c2", TestData.Now));
        await db.SaveChangesAsync(Ct);

        var list = await new ConnectionQueries(db).ListByOwnerAsync(alice, Ct);

        list.Select(connection => connection.DisplayName).ShouldBe(["Alpha", "Zeta"]);
        list.Select(connection => connection.HasCredentials).ShouldBe([false, true]);
        list.ShouldAllBe(connection => connection.Status == ConnectionStatus.Active);
        System.Text.Json.JsonSerializer.Serialize(list).ShouldNotContain("protected");
    }

    [DockerFact]
    public async Task ConnectionQueries_ListLinkedProjects_ReturnsTheProjectsOfThatConnectionOnly()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (userId, connection, project) = await TestData.AddProjectAsync(db, key: "ONE");
        var other = await TestData.AddConnectionAsync(db, userId, "https://other.atlassian.net");
        db.Projects.Add(NewProject(other.Id, userId, "TWO", "Two", "20002"));
        await db.SaveChangesAsync(Ct);

        var linked = await new ConnectionQueries(db).ListLinkedProjectsAsync(connection.Id, Ct);

        linked.Select(item => (item.ExternalId, item.ExternalKey)).ShouldBe([(project.ExternalId, "ONE")]);
    }

    // ---- ProjectQueries

    [DockerFact]
    public async Task ProjectQueries_ListForUser_ReturnsMemberProjectsByNameWithPaging()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var userId = await TestData.AddUserAsync(db);
        var strangerId = await TestData.AddUserAsync(db);
        var connection = await TestData.AddConnectionAsync(db, userId);
        db.Projects.AddRange(
            NewProject(connection.Id, userId, "C", "Charlie", "1"),
            NewProject(connection.Id, userId, "A", "Alpha", "2"),
            NewProject(connection.Id, userId, "B", "Bravo", "3"),
            NewProject(connection.Id, strangerId, "S", "Secret", "4"));
        await db.SaveChangesAsync(Ct);
        var queries = new ProjectQueries(db);

        var first = await queries.ListForUserAsync(userId, 1, 2, Ct);
        var second = await queries.ListForUserAsync(userId, 2, 2, Ct);
        var strangers = await queries.ListForUserAsync(Guid.NewGuid(), 1, 20, Ct);

        first.Items.Select(row => row.Name).ShouldBe(["Alpha", "Bravo"]);
        second.Items.Select(row => row.Name).ShouldBe(["Charlie"]);
        (first.TotalCount, first.Page, first.PageSize).ShouldBe((3, 1, 2));
        strangers.Items.ShouldBeEmpty();
        strangers.TotalCount.ShouldBe(0);
        first.Items.ShouldAllBe(row => row.TrackerType == TrackerType.Jira);
    }

    [DockerFact]
    public async Task ProjectQueries_GetDetails_ReturnsTheValueObjectsAndTheTrackerType()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);
        var queries = new ProjectQueries(db);

        var row = await queries.GetDetailsAsync(project.Id, Ct);
        var missing = await queries.GetDetailsAsync(Guid.NewGuid(), Ct);

        row.ShouldNotBeNull();
        row.Name.ShouldBe(project.Name);
        row.ExternalKey.ShouldBe("SCRUM");
        row.TrackerType.ShouldBe(TrackerType.Jira);
        row.WorkCalendar.ShouldBe(WorkCalendar.Default);
        row.ForecastParameters.ShouldBe(ForecastParameters.Default);
        row.MappingVersion.ShouldBe(1);
        missing.ShouldBeNull();
    }

    [DockerFact]
    public async Task ProjectQueries_ListStatuses_InWorkflowOrderWithUnpositionedLastAndSuggestions()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var userId = await TestData.AddUserAsync(db);
        var connection = await TestData.AddConnectionAsync(db, userId);
        var project = NewProject(connection.Id, userId, "SCRUM", "Scrum", "1");
        AddStandardStatuses(project);
        db.Projects.Add(project);
        await db.SaveChangesAsync(Ct);

        var statuses = await new ProjectQueries(db).ListStatusesAsync(project.Id, Ct);

        statuses.Select(status => status.Name).ShouldBe(["To Do", "In Progress", "Code Review", "Done", "Legacy"]);
        statuses.Single(status => status.Name == "Code Review").Role.ShouldBe(StatusRole.Waiting);
        statuses.Single(status => status.Name == "Legacy").InWorkflow.ShouldBeFalse();
        statuses.ShouldAllBe(status => status.RoleSource == RoleSource.Auto && status.Role == status.SuggestedRole);
    }

    // ---- Repositories

    [DockerFact]
    public async Task Project_WithStatusesAndMember_RoundTrips()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        Guid projectId, userId;
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            userId = await TestData.AddUserAsync(db);
            var connection = await TestData.AddConnectionAsync(db, userId);
            var project = NewProject(connection.Id, userId, "SCRUM", "Scrum", "1");
            AddStandardStatuses(project);
            projectId = project.Id;

            var repository = new ProjectRepository(db);
            repository.Add(project);
            await db.SaveChangesAsync(Ct);
        }

        await using var fresh = PostgresFixture.CreateContext(connectionString);
        var loaded = await new ProjectRepository(fresh).GetAsync(projectId, Ct);

        loaded.ShouldNotBeNull();
        loaded.Members.Single().ShouldSatisfyAllConditions(
            member => member.UserId.ShouldBe(userId),
            member => member.Role.ShouldBe(ProjectRole.TeamLead));
        loaded.Statuses.Count.ShouldBe(5);
        var review = loaded.Statuses.Single(status => status.Name == "Code Review");
        (review.ExternalStatusId, review.TrackerCategory, review.Role, review.RoleSource, review.InWorkflow, review.Position)
            .ShouldBe(("3", TrackerCategory.InProgress, StatusRole.Waiting, RoleSource.Auto, true, 3));
    }

    [DockerFact]
    public async Task ConnectionRepository_ExistsAndHasProjects_AnswerPerOwnerAndConnection()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (userId, withProject, _) = await TestData.AddProjectAsync(db, key: "ONE");
        var empty = await TestData.AddConnectionAsync(db, userId, "https://empty.atlassian.net");
        var repository = new TrackerConnectionRepository(db);

        (await repository.HasProjectsAsync(withProject.Id, Ct)).ShouldBeTrue();
        (await repository.HasProjectsAsync(empty.Id, Ct)).ShouldBeFalse();
        (await repository.ExistsAsync(userId, TrackerType.Jira, "https://empty.atlassian.net", Ct)).ShouldBeTrue();
        (await repository.ExistsAsync(userId, TrackerType.Fake, "https://empty.atlassian.net", Ct)).ShouldBeFalse();
        (await repository.ExistsAsync(Guid.NewGuid(), TrackerType.Jira, "https://empty.atlassian.net", Ct)).ShouldBeFalse();
    }

    [DockerFact]
    public async Task ProjectRepository_Exists_ChecksTheKeyWithinTheConnection()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (userId, connection, _) = await TestData.AddProjectAsync(db, key: "ONE");
        var other = await TestData.AddConnectionAsync(db, userId, "https://other.atlassian.net");
        var repository = new ProjectRepository(db);

        (await repository.ExistsAsync(connection.Id, "ONE", Ct)).ShouldBeTrue();
        (await repository.ExistsAsync(connection.Id, "TWO", Ct)).ShouldBeFalse();
        (await repository.ExistsAsync(other.Id, "ONE", Ct)).ShouldBeFalse();
    }

    // ---- Races turned into the same errors the use cases return

    [DockerFact]
    public async Task DeletingAConnectionThatHasProjects_IsConnectionInUse()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, connection, _) = await TestData.AddProjectAsync(db);
        db.ChangeTracker.Clear();

        var result = await NewUnitOfWork(db).ExecuteAsync<Unit>(
            async token =>
            {
                var tracked = await new TrackerConnectionRepository(db).GetAsync(connection.Id, token);
                new TrackerConnectionRepository(db).Remove(tracked!);
                return Unit.Value;
            },
            Ct);

        result.Error!.Code.ShouldBe("connection.in_use");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(1);
    }

    [DockerFact]
    public async Task DeletingAConnectionWithoutProjects_Succeeds()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var userId = await TestData.AddUserAsync(db);
        var connection = await TestData.AddConnectionAsync(db, userId);

        var result = await NewUnitOfWork(db).ExecuteAsync<Unit>(
            _ =>
            {
                new TrackerConnectionRepository(db).Remove(connection);
                return Task.FromResult<Result<Unit>>(Unit.Value);
            },
            Ct);

        result.IsSuccess.ShouldBeTrue();
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(0);
    }

    [DockerFact]
    public async Task AddingADuplicateConnection_IsConnectionDuplicate()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var userId = await TestData.AddUserAsync(db);
        await TestData.AddConnectionAsync(db, userId, "https://acme.atlassian.net");

        var result = await NewUnitOfWork(db).ExecuteAsync<Unit>(
            _ =>
            {
                new TrackerConnectionRepository(db).Add(
                    TrackerConnection.Create(userId, TrackerType.Jira, "Again", "https://acme.atlassian.net", AuthMode.ApiToken, "x", null, TestData.Now));
                return Task.FromResult<Result<Unit>>(Unit.Value);
            },
            Ct);

        result.Error!.Code.ShouldBe("connection.duplicate");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_connection")).ShouldBe(1);
    }

    [DockerFact]
    public async Task AddingADuplicateProject_IsProjectAlreadyExists()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (userId, connection, _) = await TestData.AddProjectAsync(db, key: "ONE");

        var result = await NewUnitOfWork(db).ExecuteAsync<Unit>(
            _ =>
            {
                new ProjectRepository(db).Add(NewProject(connection.Id, userId, "ONE", "Again", "99"));
                return Task.FromResult<Result<Unit>>(Unit.Value);
            },
            Ct);

        result.Error!.Code.ShouldBe("project.already_exists");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project")).ShouldBe(1);
    }

    // ---- Tracker catalog and factory (no database needed)

    private static TrackerCatalog Catalog(bool enableFake, params ITrackerAdapter[] adapters)
        => new(Options.Create(new TrackersOptions { EnableFake = enableFake }), new TrackerAdapterFactory(adapters));

    [Fact]
    public void TrackerCatalog_FakeEnabledAndRegistered_ListsItAvailable()
    {
        var trackers = Catalog(enableFake: true, new FakeTrackerAdapter()).List();

        trackers.ToDictionary(tracker => tracker.Type, tracker => tracker.Available).ShouldBe(new Dictionary<TrackerType, bool>
        {
            [TrackerType.Jira] = false,
            [TrackerType.AzureDevOps] = false,
            [TrackerType.Fake] = true,
        });
    }

    [Fact]
    public void TrackerCatalog_FakeDisabled_DoesNotListIt()
    {
        var trackers = Catalog(enableFake: false).List();

        trackers.Select(tracker => tracker.Type).ShouldBe([TrackerType.Jira, TrackerType.AzureDevOps]);
        trackers.ShouldAllBe(tracker => !tracker.Available);
    }

    [Fact]
    public void TrackerCatalog_FakeEnabledButNotRegistered_IsListedAsUnavailable()
        => Catalog(enableFake: true).List().Single(tracker => tracker.Type == TrackerType.Fake).Available.ShouldBeFalse();

    [Fact]
    public void TrackerAdapterFactory_ReturnsTheAdapterOfTheType_AndNullForOthers()
    {
        var fake = new FakeTrackerAdapter();
        var factory = new TrackerAdapterFactory([fake]);

        factory.IsAvailable(TrackerType.Fake).ShouldBeTrue();
        factory.Get(TrackerType.Fake).ShouldBeSameAs(fake);
        factory.IsAvailable(TrackerType.Jira).ShouldBeFalse();
        factory.Get(TrackerType.Jira).ShouldBeNull();
    }

    [Fact]
    public void TrackerAdapterFactory_TwoAdaptersForOneType_IsAConfigurationError()
        => Should.Throw<InvalidOperationException>(() => new TrackerAdapterFactory([new FakeTrackerAdapter(), new FakeTrackerAdapter()]));
}
