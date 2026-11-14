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

public class ProjectTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StatusRoleChange Change(ProjectStatus status, StatusRole role) => new(status.Id, role);

    private static UpdateStatusMappingCommand Mapping(Project project, params StatusRoleChange[] changes) => new(project.Id, changes);

    private static UpdateCalendarCommand Calendar(
        Project project,
        string? timeZone = "Europe/Kyiv",
        int[]? workDays = null,
        WorkHoursInput[]? hours = null,
        string[]? holidays = null)
        => new(
            project.Id,
            timeZone,
            workDays ?? [1, 2, 3, 4, 5],
            hours ?? [new WorkHoursInput("09:00", "18:00")],
            holidays ?? []);

    // ---- CreateProject

    [Fact]
    public async Task CreateProject_Success_AuthorIsTeamLeadWithDefaultVersionsAndSuggestedRoles()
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
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((1, 0, 1));

        project.Statuses.Count.ShouldBe(6);
        project.Statuses.ShouldAllBe(status => status.RoleSource == RoleSource.Auto && status.InWorkflow);
        project.Statuses.ToDictionary(status => status.Name, status => status.Role).ShouldBe(new Dictionary<string, StatusRole>
        {
            ["To Do"] = StatusRole.NotCounted,
            ["In Progress"] = StatusRole.InWork,
            ["Code Review"] = StatusRole.Waiting,
            ["QA"] = StatusRole.Waiting,
            ["Blocked"] = StatusRole.Waiting,
            ["Done"] = StatusRole.NotCounted,
        });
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
        result.Value.Readiness.ShouldBe(new ReadinessDto(ReadinessLevel.Red, 0, 20));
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
    public async Task CreateProject_StatusesUnavailable_StoresNothing()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.Adapter.StatusesResult = TrackerErrors.Unavailable();

        var result = await world.CreateProject().HandleAsync(new CreateProjectCommand(connection.Id, "10001"), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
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

    [Fact]
    public async Task UpdateStatusMapping_Developer_IsForbidden()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection(), author: Guid.NewGuid());
        project.AddMember(world.UserId, ProjectRole.Developer, project.Members.Single().UserId, world.Time.GetUtcNow());

        var result = await world.UpdateStatusMapping().HandleAsync(Mapping(project, Change(world.Status(project, "QA"), StatusRole.InWork)), Ct);

        result.Error!.Code.ShouldBe("project.team_lead_required");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        world.Status(project, "QA").Role.ShouldBe(StatusRole.Waiting);
    }

    [Fact]
    public async Task UpdateStatusMapping_Stranger_IsNotFound()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection(), author: Guid.NewGuid());

        var result = await world.UpdateStatusMapping().HandleAsync(Mapping(project), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task UpdateStatusMapping_UnknownStatus_IsRejectedAndNothingChanges()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        var qa = world.Status(project, "QA");

        var result = await world.UpdateStatusMapping().HandleAsync(
            Mapping(project, Change(qa, StatusRole.InWork), new StatusRoleChange(Guid.NewGuid(), StatusRole.Waiting)),
            Ct);

        result.Error!.FieldErrors!["statuses"].ShouldBe(["unknown_status"]);
        qa.Role.ShouldBe(StatusRole.Waiting);
        project.MappingVersion.ShouldBe(1);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task UpdateStatusMapping_LeavingNoInWorkStatus_IsRejectedAndNothingChanges()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        var inProgress = world.Status(project, "In Progress");
        var qa = world.Status(project, "QA");

        var result = await world.UpdateStatusMapping().HandleAsync(
            Mapping(project, Change(inProgress, StatusRole.Waiting), Change(qa, StatusRole.NotCounted)),
            Ct);

        result.Error!.FieldErrors!["statuses"].ShouldBe(["no_in_work_status"]);
        inProgress.Role.ShouldBe(StatusRole.InWork);
        qa.Role.ShouldBe(StatusRole.Waiting);
        (project.MappingVersion, project.IndexVersion).ShouldBe((1, 1));
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task UpdateStatusMapping_MovingInWorkToAnotherStatus_IsAllowed()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateStatusMapping().HandleAsync(
            Mapping(project, Change(world.Status(project, "In Progress"), StatusRole.Waiting), Change(world.Status(project, "Code Review"), StatusRole.InWork)),
            Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Changed.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateStatusMapping_ChangedRole_BumpsVersionsConfirmsAndAudits()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        var qa = world.Status(project, "QA");

        var result = await world.UpdateStatusMapping().HandleAsync(Mapping(project, Change(qa, StatusRole.InWork)), Ct);

        result.Value.Changed.ShouldBeTrue();
        result.Value.MappingVersion.ShouldBe(2);
        (project.MappingVersion, project.IndexVersion).ShouldBe((2, 2));
        qa.Role.ShouldBe(StatusRole.InWork);
        qa.RoleSource.ShouldBe(RoleSource.Confirmed);

        var qaDto = result.Value.Statuses.Single(status => status.Id == qa.Id);
        qaDto.Role.ShouldBe(StatusRole.InWork);
        qaDto.SuggestedRole.ShouldBe(StatusRole.Waiting);
        result.Value.Statuses.Select(status => status.Position).ShouldBe([1, 2, 3, 4, 5, 6]);

        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.StatusMappingChanged);
        record.ProjectId.ShouldBe(project.Id);
        JsonSerializer.Serialize(record.Details).ShouldBe(
            $$"""{"changes":[{"statusId":"{{qa.Id}}","from":"waiting","to":"inWork"}]}""");
    }

    [Fact]
    public async Task UpdateStatusMapping_SameRoles_ConfirmsWithoutVersionBumpOrAudit()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        var qa = world.Status(project, "QA");

        var result = await world.UpdateStatusMapping().HandleAsync(Mapping(project, Change(qa, StatusRole.Waiting)), Ct);

        result.Value.Changed.ShouldBeFalse();
        result.Value.MappingVersion.ShouldBe(1);
        (project.MappingVersion, project.IndexVersion).ShouldBe((1, 1));
        qa.RoleSource.ShouldBe(RoleSource.Confirmed);
        world.Status(project, "Blocked").RoleSource.ShouldBe(RoleSource.Auto);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task UpdateStatusMapping_EmptyList_ChangesNothing()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateStatusMapping().HandleAsync(Mapping(project), Ct);

        result.Value.Changed.ShouldBeFalse();
        result.Value.Statuses.Count.ShouldBe(6);
    }

    [Fact]
    public async Task UpdateStatusMapping_Validation_RejectsMissingPartsBadRolesAndDuplicates()
    {
        var validator = new UpdateStatusMappingValidator();
        var id = Guid.NewGuid();

        var missing = await validator.ValidateAsync(new UpdateStatusMappingCommand(Guid.NewGuid(), null), Ct);
        var partial = await validator.ValidateAsync(
            new UpdateStatusMappingCommand(Guid.NewGuid(), [new StatusRoleChange(null, null), new StatusRoleChange(id, (StatusRole)99)]),
            Ct);
        var duplicate = await validator.ValidateAsync(
            new UpdateStatusMappingCommand(Guid.NewGuid(), [new StatusRoleChange(id, StatusRole.Waiting), new StatusRoleChange(id, StatusRole.InWork)]),
            Ct);

        missing.Errors.Select(e => e.ErrorCode).ShouldBe(["required"]);
        partial.Errors.Select(e => (e.PropertyName, e.ErrorCode)).ShouldBe(
            [("Statuses[0].StatusId", "required"), ("Statuses[0].Role", "required"), ("Statuses[1].Role", "invalid_format")],
            ignoreOrder: true);
        duplicate.Errors.Select(e => e.ErrorCode).ShouldBe(["duplicate_status"]);
    }

    // ---- UpdateCalendar

    [Theory]
    [InlineData("Mars/Olympus_Mons", "timeZone", "invalid_time_zone")]
    [InlineData("", "timeZone", "required")]
    public async Task UpdateCalendar_BadTimeZone_ReportsTheCode(string timeZone, string field, string code)
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateCalendar().HandleAsync(Calendar(project, timeZone: timeZone), Ct);

        result.Error!.FieldErrors![field].ShouldBe([code]);
        project.MappingVersion.ShouldBe(1);
    }

    [Fact]
    public async Task UpdateCalendar_BadWorkDays_ReportsInvalidWorkDays()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateCalendar().HandleAsync(Calendar(project, workDays: [1, 8]), Ct);

        result.Error!.FieldErrors!["workDays"].ShouldBe(["invalid_work_days"]);
    }

    [Theory]
    [InlineData("18:00", "09:00")]
    [InlineData("09:00", "09:00")]
    [InlineData("9am", "18:00")]
    [InlineData("09:00", "24:00")]
    [InlineData("09:00", null)]
    public async Task UpdateCalendar_BadHours_ReportInvalidWorkHours(string from, string? to)
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateCalendar().HandleAsync(Calendar(project, hours: [new WorkHoursInput(from, to)]), Ct);

        result.Error!.FieldErrors!["workHours"].ShouldBe(["invalid_work_hours"]);
    }

    [Fact]
    public async Task UpdateCalendar_OverlappingHours_ReportOverlap()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateCalendar().HandleAsync(
            Calendar(project, hours: [new WorkHoursInput("09:00", "13:00"), new WorkHoursInput("12:00", "18:00")]),
            Ct);

        result.Error!.FieldErrors!["workHours"].ShouldBe(["overlap"]);
    }

    [Theory]
    [InlineData("1969-12-31")]
    [InlineData("2101-01-01")]
    [InlineData("2026-13-01")]
    [InlineData("01.05.2026")]
    public async Task UpdateCalendar_BadHolidays_ReportInvalidHoliday(string holiday)
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateCalendar().HandleAsync(Calendar(project, holidays: [holiday]), Ct);

        result.Error!.FieldErrors!["holidays"].ShouldBe(["invalid_holiday"]);
    }

    [Fact]
    public async Task UpdateCalendar_MissingLists_AreRequired()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateCalendar().HandleAsync(new UpdateCalendarCommand(project.Id, "Europe/Kyiv", null, null, null), Ct);

        result.Error!.FieldErrors!.Keys.ShouldBe(["workDays", "workHours"], ignoreOrder: true);
        result.Error.FieldErrors.Values.ShouldAllBe(codes => codes.SequenceEqual(new[] { "required" }));
    }

    [Fact]
    public async Task UpdateCalendar_Developer_IsForbiddenAndStranger_NotFound()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        var project = world.AddProject(connection, author: Guid.NewGuid());
        var strangerResult = await world.UpdateCalendar().HandleAsync(Calendar(project), Ct);
        project.AddMember(world.UserId, ProjectRole.Developer, project.Members.Single().UserId, world.Time.GetUtcNow());

        var developerResult = await world.UpdateCalendar().HandleAsync(Calendar(project, timeZone: "UTC"), Ct);

        strangerResult.Error!.Code.ShouldBe("project.not_found");
        developerResult.Error!.Code.ShouldBe("project.team_lead_required");
        project.WorkCalendar.ShouldBe(WorkCalendar.Default);
    }

    [Fact]
    public async Task UpdateCalendar_Change_BumpsVersionsAuditsBeforeAndAfterAndReturnsTheProject()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateCalendar().HandleAsync(
            Calendar(project, timeZone: "UTC", workDays: [1, 2, 3, 4], hours: [new WorkHoursInput("08:00", "12:00"), new WorkHoursInput("13:00", "17:00")], holidays: ["2026-05-01"]),
            Ct);

        result.IsSuccess.ShouldBeTrue();
        (project.MappingVersion, project.IndexVersion).ShouldBe((2, 2));
        result.Value.MappingVersion.ShouldBe(2);
        result.Value.WorkDayMinutes.ShouldBe(480);
        JsonSerializer.Serialize(result.Value.WorkCalendar).ShouldBe(
            """{"TimeZone":"UTC","WorkDays":[1,2,3,4],"WorkHours":[{"From":"08:00","To":"12:00"},{"From":"13:00","To":"17:00"}],"Holidays":["2026-05-01"]}""");

        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.CalendarChanged);
        const string Before = """{"TimeZone":"Europe/Kyiv","WorkDays":[1,2,3,4,5],"WorkHours":[{"From":"09:00","To":"18:00"}],"Holidays":[]}""";
        const string After = """{"TimeZone":"UTC","WorkDays":[1,2,3,4],"WorkHours":[{"From":"08:00","To":"12:00"},{"From":"13:00","To":"17:00"}],"Holidays":["2026-05-01"]}""";
        JsonSerializer.Serialize(record.Details).ShouldBe("{\"before\":" + Before + ",\"after\":" + After + "}");
    }

    [Fact]
    public async Task UpdateCalendar_SameCalendar_ChangesNothing()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var result = await world.UpdateCalendar().HandleAsync(Calendar(project), Ct);

        result.IsSuccess.ShouldBeTrue();
        (project.MappingVersion, project.IndexVersion).ShouldBe((1, 1));
        world.Audit.Records.ShouldBeEmpty();
    }

    // ---- Queries and DTOs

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

        var dto = await world.Dtos.CreateAsync(project, TrackerType.Jira, Ct);

        dto.Readiness.ShouldBe(new ReadinessDto(expected, eligible, 20));
    }

    [Fact]
    public async Task ProjectDto_Thresholds_AreConfigurable()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        world.Readiness.Eligible = 10;
        var dtos = new ProjectDtoFactory(world.Readiness, world.Adapters, Options.Create(new ReadinessOptions { YellowFrom = 5, GreenFrom = 10 }));

        (await dtos.CreateAsync(project, TrackerType.Jira, Ct)).Readiness.Level.ShouldBe(ReadinessLevel.Green);
    }

    [Fact]
    public async Task ProjectDto_CapabilitiesComeFromTheAdapter_AndAreFalseWithoutOne()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        world.Adapter.Capabilities = new TrackerCapabilities(true, true, true, false, 50);

        var withAdapter = await world.Dtos.CreateAsync(project, TrackerType.Jira, Ct);
        var withoutAdapter = await world.Dtos.CreateAsync(project, TrackerType.AzureDevOps, Ct);

        withAdapter.Capabilities.ShouldBe(new CapabilitiesDto(true, false));
        withoutAdapter.Capabilities.ShouldBe(new CapabilitiesDto(false, false));
    }

    [Fact]
    public async Task ProjectDto_CarriesTheDocumentedParametersAndAnEmptyComplexityMapping()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());

        var dto = await world.Dtos.CreateAsync(project, TrackerType.Jira, Ct);

        dto.WorkDayMinutes.ShouldBe(540);
        dto.ForecastParameters.ShouldBe(ForecastParametersDto.From(ForecastParameters.Default));
        dto.ForecastParameters.NMin.ShouldBe(20);
        dto.ForecastParameters.Omega.Text.ShouldBe(2);
        dto.ComplexityMapping.Source.ShouldBe(ComplexitySource.Auto);
        dto.ComplexityMapping.BuiltAt.ShouldBeNull();
        dto.ComplexityMapping.Rules.ShouldBeEmpty();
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
    public async Task ListProjectStatuses_TeamLeadOnly_InWorkflowOrderWithSuggestions()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        var mine = world.AddProject(connection);
        var asDeveloper = world.AddProject(connection, author: Guid.NewGuid(), key: "DEV");
        asDeveloper.AddMember(world.UserId, ProjectRole.Developer, asDeveloper.Members.Single().UserId, world.Time.GetUtcNow());
        var handler = new ListProjectStatusesHandler(world.Access, world.ProjectQueries);

        var own = await handler.HandleAsync(new ListProjectStatusesQuery(mine.Id), Ct);
        var forbidden = await handler.HandleAsync(new ListProjectStatusesQuery(asDeveloper.Id), Ct);

        own.Value.Select(status => (status.Name, status.Role, status.SuggestedRole, status.RoleSource)).ShouldBe(
        [
            ("To Do", StatusRole.NotCounted, StatusRole.NotCounted, RoleSource.Auto),
            ("In Progress", StatusRole.InWork, StatusRole.InWork, RoleSource.Auto),
            ("Code Review", StatusRole.Waiting, StatusRole.Waiting, RoleSource.Auto),
            ("QA", StatusRole.Waiting, StatusRole.Waiting, RoleSource.Auto),
            ("Blocked", StatusRole.Waiting, StatusRole.Waiting, RoleSource.Auto),
            ("Done", StatusRole.NotCounted, StatusRole.NotCounted, RoleSource.Auto),
        ]);
        forbidden.Error!.Code.ShouldBe("project.team_lead_required");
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
