using Microsoft.EntityFrameworkCore;
using Planner.Domain.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;

namespace Planner.Infrastructure.IntegrationTests;

/// <summary>CHECK constraints, unique and partial indexes, and delete rules, exercised with direct SQL where EF would prevent the violation.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public class ConstraintTests
{
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";

    private readonly PostgresFixture _postgres;

    public ConstraintTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private async Task<(string ConnectionString, Guid UserId, TrackerConnection Connection, Project Project)> SeedAsync()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (userId, connection, project) = await TestData.AddProjectAsync(db);
        await db.SaveChangesAsync();
        return (connectionString, userId, connection, project);
    }

    public static TheoryData<string, string> InvalidEnumUpdates() => new()
    {
        { "UPDATE planner.tracker_connection SET tracker_type = 'bogus'", "tracker_type" },
        { "UPDATE planner.tracker_connection SET auth_mode = 'bogus'", "auth_mode" },
        { "UPDATE planner.tracker_connection SET status = 'bogus'", "status" },
        { "UPDATE planner.project_member SET role = 'owner'", "project_member role" },
        { "UPDATE planner.project_member SET role = 'TeamLead'", "pascal-case spelling" },
    };

    [DockerTheory]
    [MemberData(nameof(InvalidEnumUpdates))]
    public async Task CheckConstraint_RejectsAnInvalidValue(string sql, string description)
    {
        var (connectionString, _, _, _) = await SeedAsync();

        (await Sql.SqlStateOfAsync(connectionString, sql)).ShouldBe(CheckViolation, description);
    }

    [DockerFact]
    public async Task CheckConstraint_AcceptsEveryValidValue()
    {
        var (connectionString, _, _, _) = await SeedAsync();

        (await Sql.SqlStateOfAsync(connectionString, "UPDATE planner.project_member SET role = 'developer'")).ShouldBeNull();
        (await Sql.SqlStateOfAsync(connectionString, "UPDATE planner.tracker_connection SET status = 'revoked', auth_mode = 'oauth', tracker_type = 'azure_devops'")).ShouldBeNull();
    }

    [DockerFact]
    public async Task TrackerConnection_OwnerTypeAndUrl_AreUnique()
    {
        var (connectionString, userId, connection, _) = await SeedAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        db.TrackerConnections.Add(TrackerConnection.Create(userId, TrackerType.Jira, "Duplicate", connection.BaseUrl, AuthMode.ApiToken, "x", null, TestData.Now));
        await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [DockerFact]
    public async Task TrackerConnection_SameUrlForAnotherTypeOrOwner_IsAllowed()
    {
        var (connectionString, userId, connection, _) = await SeedAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var otherUser = await TestData.AddUserAsync(db);

        db.TrackerConnections.Add(TrackerConnection.Create(userId, TrackerType.Fake, "Demo", connection.BaseUrl, AuthMode.None, "x", null, TestData.Now));
        db.TrackerConnections.Add(TrackerConnection.Create(otherUser, TrackerType.Jira, "Other owner", connection.BaseUrl, AuthMode.ApiToken, "x", null, TestData.Now));

        await Should.NotThrowAsync(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [DockerFact]
    public async Task TrackerPerson_ExternalAccountIsUniquePerConnection()
    {
        var (connectionString, _, connection, _) = await SeedAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        db.TrackerPeople.Add(TrackerPerson.Create(connection.Id, "acc-1", false, TestData.Now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.TrackerPeople.Add(TrackerPerson.Create(connection.Id, "acc-1", false, TestData.Now));

        await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [DockerFact]
    public async Task TrackerPerson_OneUserLinksOneAccountPerConnection_ButManyUnlinkedAreAllowed()
    {
        var (connectionString, userId, connection, _) = await SeedAsync();
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var first = TrackerPerson.Create(connection.Id, "acc-1", false, TestData.Now);
            first.LinkTo(userId);
            db.TrackerPeople.AddRange(first, TrackerPerson.Create(connection.Id, "acc-2", false, TestData.Now), TrackerPerson.Create(connection.Id, "acc-3", false, TestData.Now));
            await Should.NotThrowAsync(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var second = TrackerPerson.Create(connection.Id, "acc-4", false, TestData.Now);
            second.LinkTo(userId);
            db.TrackerPeople.Add(second);

            await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        }
    }

    [DockerFact]
    public async Task TrackerPerson_UserDeletion_UnlinksButKeepsThePerson()
    {
        var (connectionString, _, connection, _) = await SeedAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var linkedUser = await TestData.AddUserAsync(db);
        var person = TrackerPerson.Create(connection.Id, "acc-1", false, TestData.Now);
        person.LinkTo(linkedUser);
        db.TrackerPeople.Add(person);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await Sql.ExecuteAsync(connectionString, "DELETE FROM identity.asp_net_users WHERE id = @id", ("id", linkedUser));

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_person WHERE linked_user_id IS NULL")).ShouldBe(1);
    }

    [DockerFact]
    public async Task Project_ConnectionAndKeyAreUnique()
    {
        var (connectionString, userId, connection, _) = await SeedAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);

        db.Projects.Add(TestData.NewProject(connection.Id, userId, key: "SCRUM", name: "Same key again"));

        await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [DockerFact]
    public async Task DeletingAProject_RemovesItsMembers()
    {
        var (connectionString, _, _, project) = await SeedAsync();
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var other = await TestData.AddUserAsync(db);
            var loaded = await db.Projects.Include(p => p.Members).SingleAsync(TestContext.Current.CancellationToken);
            loaded.AddMember(other, ProjectRole.Developer, loaded.Members.First().UserId, TestData.Now);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project_member")).ShouldBe(2);

        await Sql.ExecuteAsync(connectionString, "DELETE FROM planner.project WHERE id = @id", ("id", project.Id));

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project_member")).ShouldBe(0);
    }

    [DockerFact]
    public async Task DeletingAConnectionThatHasAProject_IsRestricted()
    {
        var (connectionString, _, connection, _) = await SeedAsync();

        var state = await Sql.SqlStateOfAsync(connectionString, "DELETE FROM planner.tracker_connection WHERE id = @id", ("id", connection.Id));

        state.ShouldBe(ForeignKeyViolation);
    }

    [DockerFact]
    public async Task DeletingAConnectionWithoutProjects_RemovesItsPeople()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var owner = await TestData.AddUserAsync(db);
        var connection = await TestData.AddConnectionAsync(db, owner);
        db.TrackerPeople.Add(TrackerPerson.Create(connection.Id, "acc-1", false, TestData.Now));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await Sql.ExecuteAsync(connectionString, "DELETE FROM planner.tracker_connection WHERE id = @id", ("id", connection.Id));

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.tracker_person")).ShouldBe(0);
    }

    [DockerFact]
    public async Task DeletingAUserWhoOwnsAConnection_IsRestricted()
    {
        var (connectionString, userId, _, _) = await SeedAsync();

        var state = await Sql.SqlStateOfAsync(connectionString, "DELETE FROM identity.asp_net_users WHERE id = @id", ("id", userId));

        state.ShouldBe(ForeignKeyViolation);
    }

    [DockerFact]
    public async Task DeletingAMemberUser_RemovesTheMembershipAndKeepsTheProject()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (_, _, project) = await TestData.AddProjectAsync(db);
        var developer = await TestData.AddUserAsync(db);
        project.AddMember(developer, ProjectRole.Developer, project.Members.Single().UserId, TestData.Now);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await Sql.ExecuteAsync(connectionString, "DELETE FROM identity.asp_net_users WHERE id = @id", ("id", developer));

        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project_member")).ShouldBe(1);
        (await Sql.ScalarAsync<long>(connectionString, "SELECT count(*) FROM planner.project")).ShouldBe(1);
    }

    [DockerFact]
    public async Task Version_Columns_HaveDocumentedDefaults()
    {
        var (connectionString, _, _, project) = await SeedAsync();

        var versions = await Sql.ScalarAsync<string>(
            connectionString,
            "SELECT work_day_minutes || '/' || complexity_mapping_version || '/' || index_version FROM planner.project WHERE id = @id",
            ("id", project.Id));

        versions.ShouldBe("480/0/1");
        Ids.New().ShouldNotBe(Guid.Empty);
    }
}
