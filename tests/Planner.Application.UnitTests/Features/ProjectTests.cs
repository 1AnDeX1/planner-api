using System.Text.Json;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Projects;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

[Trait("UC", "UC-01")]
public class ProjectTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;


    [Fact]
    public async Task CreateProject_Success_AuthorIsTeamLeadWithDefaultVersions()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();

        var result = await world.CreateProject().HandleAsync(new CreateProjectCommand(connection.Id, "10001"), Ct);

        result.IsSuccess.ShouldBeTrue();
        var project = world.Projects.Items.Single();
        project.ConnectionId.ShouldBe(connection.Id);
        project.ExternalKey.ShouldBe("DEMO");
        project.Name.ShouldBe("Demo Shop");
        project.Members.Single().ShouldSatisfyAllConditions(
            member => member.UserId.ShouldBe(world.UserId),
            member => member.Role.ShouldBe(ProjectRole.TeamLead));
        (project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((0, 1));
        project.WorkDayMinutes.ShouldBe(480);

    }

    [Fact]
    public async Task CreateProject_TakesKeyAndNameFromTheTrackerAndRecordsAudit()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();

        var result = await world.CreateProject().HandleAsync(new CreateProjectCommand(connection.Id, "10002"), Ct);

        result.Value.ExternalKey.ShouldBe("SMALL");
        result.Value.Name.ShouldBe("Small Project");
        result.Value.TrackerType.ShouldBe(TrackerType.Jira);
        result.Value.Readiness.ShouldBe(new ReadinessDto(ReadinessLevel.Red, 0, 5, new SourceCountsDto(0, 0)));
        world.Audit.Records.Count.ShouldBe(1);
        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.ProjectCreated);
        record.ProjectId.ShouldBe(result.Value.Id);
        record.TargetType.ShouldBe("project");
        JsonSerializer.Serialize(record.Details).ShouldNotContain("secret");
    }

    [Fact]
    public async Task CreateProject_ForeignConnection_IsNotFound()
    {
        var world = new TrackerWorld();
        var foreign = world.AddConnection(owner: Guid.NewGuid());

        var result = await world.CreateProject().HandleAsync(new CreateProjectCommand(foreign.Id, "10001"), Ct);

        result.Error!.Code.ShouldBe("connection.not_found");
        world.Projects.Items.ShouldBeEmpty();
        world.Adapter.Seen.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreateProject_UnknownExternalProject_IsAValidationErrorOnTheField()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();

        var result = await world.CreateProject().HandleAsync(new CreateProjectCommand(connection.Id, "99999"), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        result.Error.FieldErrors!["externalProjectId"].ShouldBe(["not_found"]);
        world.Projects.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreateProject_AlreadyLinked_IsAConflict()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.AddProject(connection);

        var result = await world.CreateProject().HandleAsync(new CreateProjectCommand(connection.Id, "10001"), Ct);

        result.Error!.Code.ShouldBe("project.already_exists");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        world.Projects.Items.Count.ShouldBe(1);
    }

    [Fact]
    public async Task CreateProject_TrackerUnavailable_StoresNothing()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.Adapter.ProjectsResult = TrackerErrors.Unavailable();

        var result = await world.CreateProject().HandleAsync(new CreateProjectCommand(connection.Id, "10001"), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
        result.Error.Type.ShouldBe(ErrorType.ExternalService);
        world.Projects.Items.ShouldBeEmpty();
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreateProject_Validation_RequiresBothFields()
    {
        var result = await new CreateProjectValidator().ValidateAsync(new CreateProjectCommand(null, " "), Ct);

        result.Errors.Select(e => (e.PropertyName, e.ErrorCode)).ShouldBe([("ConnectionId", "required"), ("ExternalProjectId", "required")], ignoreOrder: true);
    }

    // ---- UpdateStatusMapping

    [Theory]
    [InlineData(0, ReadinessLevel.Red)]
    [InlineData(49, ReadinessLevel.Red)]
    [InlineData(50, ReadinessLevel.Yellow)]
    [InlineData(199, ReadinessLevel.Yellow)]
    [InlineData(200, ReadinessLevel.Green)]
    public async Task ProjectDto_Readiness_FollowsTheConfiguredThresholds(int eligible, ReadinessLevel expected)
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        world.Readiness.Eligible = eligible;

        var dto = await world.Dtos.CreateAsync(project, TrackerType.Jira, false, Ct);

        dto.Readiness.ShouldBe(new ReadinessDto(expected, eligible, 5, new SourceCountsDto(eligible, 0)));
    }

    [Fact]
    public async Task ProjectDto_Thresholds_AreConfigurable()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        world.Readiness.Eligible = 10;
        var dtos = new ProjectDtoFactory(world.Readiness, world.Adapters, Options.Create(new ReadinessOptions { YellowFrom = 5, GreenFrom = 10 }));

        (await dtos.CreateAsync(project, TrackerType.Jira, false, Ct)).Readiness.Level.ShouldBe(ReadinessLevel.Green);
    }

    [Fact]
    public async Task ProjectDto_CapabilitiesComeFromTheAdapter_AndAreFalseWithoutOne()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        world.Adapter.Capabilities = new TrackerCapabilities(true, true, true, false, 50);

        var withAdapter = await world.Dtos.CreateAsync(project, TrackerType.Jira, false, Ct);
        var withoutAdapter = await world.Dtos.CreateAsync(project, TrackerType.AzureDevOps, false, Ct);

        withAdapter.Capabilities.ShouldBe(new CapabilitiesDto(true, false, false));
        withoutAdapter.Capabilities.ShouldBe(new CapabilitiesDto(false, false, false));
    }

    [Fact]
    public async Task ProjectDto_CarriesTheDocumentedParametersAndAnEmptyComplexityMapping()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var dto = await world.Dtos.CreateAsync(project, TrackerType.Jira, false, Ct);

        dto.WorkDayMinutes.ShouldBe(480);
        dto.ForecastParameters.ShouldBe(ForecastParametersDto.From(ForecastParameters.Default));
        dto.ForecastParameters.NMin.ShouldBe(5);
        dto.ForecastParameters.AlphaText.ShouldBe(0.6);
    }

    [Fact]
    public async Task GetProject_MemberSeesIt_StrangerGetsNotFound()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        var mine = world.AddProject(connection);
        var foreign = world.AddProject(connection, author: Guid.NewGuid(), key: "OTHER");
        var handler = new GetProjectHandler(world.Access, world.ProjectQueries, world.Dtos);

        var own = await handler.HandleAsync(new GetProjectQuery(mine.Id), Ct);
        var other = await handler.HandleAsync(new GetProjectQuery(foreign.Id), Ct);

        own.Value.Id.ShouldBe(mine.Id);
        other.Error!.Code.ShouldBe("project.not_found");
    }

    [Fact]
    public async Task ListProjects_ReturnsOnlyMemberProjectsByNameWithPaging()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.AddProject(connection, key: "B");
        world.AddProject(connection, key: "A");
        world.AddProject(connection, author: Guid.NewGuid(), key: "FOREIGN");
        var handler = new ListProjectsHandler(world.CurrentUser, world.ProjectQueries, world.Dtos);

        var result = await handler.HandleAsync(new ListProjectsQuery(1, 1), Ct);

        result.Value.TotalCount.ShouldBe(2);
        result.Value.Items.Count.ShouldBe(1);
        (result.Value.Page, result.Value.PageSize).ShouldBe((1, 1));
    }

    [Theory]
    [InlineData(0, 20, "Page")]
    [InlineData(1, 0, "PageSize")]
    [InlineData(1, 101, "PageSize")]
    public async Task ListProjects_Validation_RejectsOutOfRangePaging(int page, int pageSize, string field)
    {
        var result = await new ListProjectsValidator().ValidateAsync(new ListProjectsQuery(page, pageSize), Ct);

        result.Errors.Select(e => (e.PropertyName, e.ErrorCode)).ShouldBe([(field, "out_of_range")]);
    }

    [Fact]
    public async Task ListProjects_Validation_AcceptsTheLimits()
    {
        var validator = new ListProjectsValidator();

        (await validator.ValidateAsync(new ListProjectsQuery(1, 1), Ct)).IsValid.ShouldBeTrue();
        (await validator.ValidateAsync(new ListProjectsQuery(7, 100), Ct)).IsValid.ShouldBeTrue();
    }
}
