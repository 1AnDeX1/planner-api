using Planner.Application.Common;
using Planner.Domain.Common;
using Planner.Domain.Projects;
using Planner.Infrastructure.IntegrationTests.Support;
using Planner.Infrastructure.Persistence.Queries;

namespace Planner.Infrastructure.IntegrationTests;

[Collection(PostgresCollectionDefinition.Name)]
public class AccessAndQueryTests
{
    private readonly PostgresFixture _postgres;

    public AccessAndQueryTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private async Task<(string ConnectionString, Guid ProjectId, Guid LeadId, Guid DeveloperId, Guid OutsiderId)> SeedAsync()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        await using var db = PostgresFixture.CreateContext(connectionString);
        var (leadId, _, project) = await TestData.AddProjectAsync(db);
        var developerId = await TestData.AddUserAsync(db);
        var outsiderId = await TestData.AddUserAsync(db);
        project.AddMember(developerId, ProjectRole.Developer, leadId, TestData.Now);
        await db.SaveChangesAsync();
        return (connectionString, project.Id, leadId, developerId, outsiderId);
    }

    private static ProjectAccess AccessFor(string connectionString, Guid? userId)
        => new(PostgresFixture.CreateContext(connectionString), new FakeCurrentUser(userId));

    [DockerFact]
    public async Task RequireMember_Member_ReturnsTheMembership()
    {
        var (connectionString, projectId, _, developerId, _) = await SeedAsync();

        var result = await AccessFor(connectionString, developerId).RequireMemberAsync(projectId, TestContext.Current.CancellationToken);

        result.Value.ShouldBe(new Planner.Application.Abstractions.Security.ProjectMembership(projectId, developerId, ProjectRole.Developer));
    }

    [DockerFact]
    public async Task RequireMember_NotAMemberAndUnknownProject_GiveTheSameNotFound()
    {
        var (connectionString, projectId, _, _, outsiderId) = await SeedAsync();
        var access = AccessFor(connectionString, outsiderId);

        var foreign = await access.RequireMemberAsync(projectId, TestContext.Current.CancellationToken);
        var unknown = await access.RequireMemberAsync(Ids.New(), TestContext.Current.CancellationToken);

        foreign.Error.ShouldBe(unknown.Error);
        foreign.Error!.Code.ShouldBe("project.not_found");
        foreign.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [DockerFact]
    public async Task RequireTeamLead_TeamLead_Succeeds_Developer_IsForbidden_Outsider_IsNotFound()
    {
        var (connectionString, projectId, leadId, developerId, outsiderId) = await SeedAsync();

        (await AccessFor(connectionString, leadId).RequireTeamLeadAsync(projectId, TestContext.Current.CancellationToken)).Value.Role.ShouldBe(ProjectRole.TeamLead);

        var developer = await AccessFor(connectionString, developerId).RequireTeamLeadAsync(projectId, TestContext.Current.CancellationToken);
        developer.Error!.Code.ShouldBe("project.team_lead_required");
        developer.Error.Type.ShouldBe(ErrorType.Forbidden);

        var outsider = await AccessFor(connectionString, outsiderId).RequireTeamLeadAsync(projectId, TestContext.Current.CancellationToken);
        outsider.Error!.Code.ShouldBe("project.not_found");
    }

    [DockerFact]
    public async Task Require_NotAuthenticated_IsUnauthorized()
    {
        var (connectionString, projectId, _, _, _) = await SeedAsync();

        var member = await AccessFor(connectionString, null).RequireMemberAsync(projectId, TestContext.Current.CancellationToken);
        var lead = await AccessFor(connectionString, null).RequireTeamLeadAsync(projectId, TestContext.Current.CancellationToken);

        member.Error!.Type.ShouldBe(ErrorType.Unauthorized);
        lead.Error!.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [DockerFact]
    public async Task MeQueries_ReturnsMembershipsByNameWithRoles()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        Guid userId;
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            userId = await TestData.AddUserAsync(db);
            var connection = await TestData.AddConnectionAsync(db, userId);
            var zeta = Project.Create(connection.Id, "1", "ZETA", "Zeta", userId, TestData.Now);
            var alpha = Project.Create(connection.Id, "2", "ALPHA", "Alpha", userId, TestData.Now);
            var otherLead = await TestData.AddUserAsync(db);
            var beta = Project.Create(connection.Id, "3", "BETA", "Beta", otherLead, TestData.Now);
            beta.AddMember(userId, ProjectRole.Developer, otherLead, TestData.Now);
            var foreign = Project.Create(connection.Id, "4", "FOREIGN", "Foreign", otherLead, TestData.Now);
            db.Projects.AddRange(zeta, alpha, beta, foreign);
            await db.SaveChangesAsync();
        }

        await using var query = PostgresFixture.CreateContext(connectionString);
        var memberships = await new MeQueries(query).GetMembershipsAsync(userId, TestContext.Current.CancellationToken);

        memberships.Select(m => (m.ProjectName, m.Role)).ShouldBe(
        [
            ("Alpha", ProjectRole.TeamLead),
            ("Beta", ProjectRole.Developer),
            ("Zeta", ProjectRole.TeamLead),
        ]);
    }

    [DockerFact]
    public async Task MeQueries_ExcludesArchivedProjects_AndReturnsEmptyForNewUsers()
    {
        var connectionString = await _postgres.CreateDatabaseAsync();
        Guid userId;
        Guid newcomer;
        await using (var db = PostgresFixture.CreateContext(connectionString))
        {
            var (leadId, _, _) = await TestData.AddProjectAsync(db);
            userId = leadId;
            newcomer = await TestData.AddUserAsync(db);
        }

        await Sql.ExecuteAsync(connectionString, "UPDATE planner.project SET archived_at = now()");

        await using var query = PostgresFixture.CreateContext(connectionString);
        (await new MeQueries(query).GetMembershipsAsync(userId, TestContext.Current.CancellationToken)).ShouldBeEmpty();
        (await new MeQueries(query).GetMembershipsAsync(newcomer, TestContext.Current.CancellationToken)).ShouldBeEmpty();
    }
}
