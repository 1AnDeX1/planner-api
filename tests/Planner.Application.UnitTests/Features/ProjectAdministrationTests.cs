using System.Text.Json;
using Planner.Application.Common;
using Planner.Application.Features.Audit;
using Planner.Application.Features.Members;
using Planner.Application.Features.Projects;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 09: members, complexity mapping, forecast parameters, the audit journal and deleting a project.</summary>
public class ProjectAdministrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The signed-in user leads the project (the common case).</summary>
    private static (TrackerWorld World, Project Project) LedProject()
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        return (world, project);
    }

    private static ForecastParametersPatch Patch(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new ForecastParametersPatch(document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone()));
    }

    private static string Serialize(object? value) => JsonSerializer.Serialize(value);

    private static Dictionary<string, string[]> Fields(Error error) => error.FieldErrors!.ToDictionary(pair => pair.Key, pair => pair.Value);

    /// <summary>The field errors as sorted <c>field=code,code</c> lines: Shouldly compares the arrays inside a dictionary by reference.</summary>
    private static string[] Flatten(Error error)
        => [.. error.FieldErrors!.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={string.Join(',', pair.Value)}")];

    private static string[] ValidationCodes<T>(FluentValidation.IValidator<T> validator, T instance, string field)
        => [.. validator.Validate(instance).Errors.Where(error => error.PropertyName.Equals(field, StringComparison.OrdinalIgnoreCase)).Select(error => error.ErrorCode)];

    // ---- 2. who may do what

    public static TheoryData<string> Functions() => new()
    {
        "listMembers", "addMember", "changeMemberRole", "removeMember",
        "getForecastParameters", "updateForecastParameters", "listAuditEntries", "deleteProject",
    };

    private static async Task<Result> Invoke(string function, TrackerWorld world, Project project, CancellationToken ct)
    {
        var id = project.Id;
        return function switch
        {
            "listMembers" => await world.ListMembers().HandleAsync(new ListMembersQuery(id), ct),
            "addMember" => await world.AddMember().HandleAsync(new AddMemberCommand(id, "x@example.com", "developer"), ct),
            "changeMemberRole" => await world.ChangeMemberRole().HandleAsync(new ChangeMemberRoleCommand(id, Guid.NewGuid(), "developer"), ct),
            "removeMember" => await world.RemoveMember().HandleAsync(new RemoveMemberCommand(id, Guid.NewGuid()), ct),
            "getForecastParameters" => await world.GetForecastParameters().HandleAsync(new GetForecastParametersQuery(id), ct),
            "updateForecastParameters" => await world.UpdateForecastParameters().HandleAsync(
                new UpdateForecastParametersCommand(id, Patch("""{"k":5}""")), ct),
            "listAuditEntries" => await world.ListAuditEntries().HandleAsync(new ListAuditEntriesQuery(id, 1, 20, null, null, null), ct),
            "deleteProject" => await world.DeleteProject().HandleAsync(new DeleteProjectCommand(id, "DEMO"), ct),
            _ => throw new ArgumentOutOfRangeException(nameof(function)),
        };
    }

    [Trait("UC", "UC-08")]
    [Trait("UC", "UC-09")]
    [Theory]
    [MemberData(nameof(Functions))]
    public async Task EveryFunction_Developer_IsForbiddenAndChangesNothing(string function)
    {
        var world = new TrackerWorld();
        var lead = Guid.NewGuid();
        var project = world.AddProject(world.AddConnection(), author: lead);
        project.AddMember(world.UserId, ProjectRole.Developer, lead, world.Time.GetUtcNow());
        var versions = project.IndexVersion;

        var result = await Invoke(function, world, project, Ct);

        result.Error!.Code.ShouldBe("project.team_lead_required");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        world.Audit.Records.ShouldBeEmpty();
        world.Projects.DeletedWithData.ShouldBeEmpty();
        world.Identity.EmailLookups.ShouldBeEmpty();
        project.IndexVersion.ShouldBe(versions);
    }

    [Trait("UC", "UC-08")]
    [Trait("UC", "UC-09")]
    [Theory]
    [MemberData(nameof(Functions))]
    public async Task EveryFunction_Stranger_GetsNotFound(string function)
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection(), author: Guid.NewGuid());

        var result = await Invoke(function, world, project, Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
        world.Audit.Records.ShouldBeEmpty();
        world.Projects.DeletedWithData.ShouldBeEmpty();
        world.Identity.EmailLookups.ShouldBeEmpty();
    }

    [Trait("UC", "UC-08")]
    [Trait("UC", "UC-09")]
    [Theory]
    [MemberData(nameof(Functions))]
    public async Task EveryFunction_UnknownProject_LooksLikeAStranger(string function)
    {
        var world = new TrackerWorld();
        var project = world.AddProject(world.AddConnection());
        world.Projects.Items.Clear();

        var result = await Invoke(function, world, project, Ct);

        result.Error!.Code.ShouldBe("project.not_found");
    }

    // ---- 3. members

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task ListMembers_TeamLeadsFirstThenByName_WithOneIdentityQuery()
    {
        var (world, project) = LedProject();
        world.AddUserAsMember(project, "zed@example.com", ProjectRole.Developer, "Zed");
        world.AddUserAsMember(project, "amy@example.com", ProjectRole.Developer, "amy");
        world.AddUserAsMember(project, "bob@example.com", ProjectRole.TeamLead, "Bob");
        world.Identity.AddUser("ann@example.com", "password-123456", "Ann"); // registered, but not a member: must not appear

        var result = await world.ListMembers().HandleAsync(new ListMembersQuery(project.Id), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Select(member => member.DisplayName).ShouldBe(["Bob", "amy", "Zed"], "the lead has no identity record in this fake and is left out");
        result.Value.Select(member => member.Role).ShouldBe([ProjectRole.TeamLead, ProjectRole.Developer, ProjectRole.Developer]);
        result.Value.Select(member => member.Email).ShouldBe(["bob@example.com", "amy@example.com", "zed@example.com"]);
        world.Identity.ListByIdsCalls.ShouldBe(1);
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task AddMember_NormalizesTheEmail_AddsTheUserAndAuditsWithoutTheAddress()
    {
        var (world, project) = LedProject();
        var dan = world.Identity.AddUser("dan@example.com", "password-123456", "Dan");

        var result = await world.AddMember().HandleAsync(new AddMemberCommand(project.Id, "  DAN@Example.COM ", "developer"), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.Identity.EmailLookups.ShouldBe(["dan@example.com"]);
        result.Value.ShouldSatisfyAllConditions(
            member => member.UserId.ShouldBe(dan.Id),
            member => member.Role.ShouldBe(ProjectRole.Developer),
            member => member.Email.ShouldBe("dan@example.com"),
            member => member.DisplayName.ShouldBe("Dan"));
        project.Members.Single(member => member.UserId == dan.Id).AddedByUserId.ShouldBe(world.UserId);

        var record = world.Audit.Records.Single();
        record.ShouldSatisfyAllConditions(
            r => r.Action.ShouldBe(AuditActions.MemberAdded),
            r => r.ProjectId.ShouldBe(project.Id),
            r => r.TargetType.ShouldBe("user"),
            r => r.TargetId.ShouldBe(dan.Id.ToString()));
        record.Details!.ShouldBe(new Dictionary<string, object?> { ["role"] = "developer" });
        Serialize(record).ToLowerInvariant().ShouldNotContain("dan@example.com");
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task AddMember_AsTeamLead_IsAccepted()
    {
        var (world, project) = LedProject();
        world.Identity.AddUser("dan@example.com", "password-123456", "Dan");

        var result = await world.AddMember().HandleAsync(new AddMemberCommand(project.Id, "dan@example.com", "teamLead"), Ct);

        result.Value.Role.ShouldBe(ProjectRole.TeamLead);
        world.Audit.Records.Single().Details!["role"].ShouldBe("teamLead");
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task AddMember_UnknownAddress_IsUserNotFound()
    {
        var (world, project) = LedProject();

        var result = await world.AddMember().HandleAsync(new AddMemberCommand(project.Id, "nobody@example.com", "developer"), Ct);

        result.Error!.Code.ShouldBe("member.user_not_found");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
        project.Members.Count.ShouldBe(1);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task AddMember_InactiveUser_IsUserNotFound()
    {
        var (world, project) = LedProject();
        world.Identity.AddUser("gone@example.com", "password-123456", "Gone", isActive: false);

        var result = await world.AddMember().HandleAsync(new AddMemberCommand(project.Id, "gone@example.com", "developer"), Ct);

        result.Error!.Code.ShouldBe("member.user_not_found");
        project.Members.Count.ShouldBe(1);
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task AddMember_AlreadyAMember_IsAConflict()
    {
        var (world, project) = LedProject();
        world.AddUserAsMember(project, "dan@example.com", ProjectRole.Developer);

        var result = await world.AddMember().HandleAsync(new AddMemberCommand(project.Id, "DAN@example.com", "teamLead"), Ct);

        result.Error!.Code.ShouldBe("member.already_exists");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        project.Members.Single(member => member.UserId != world.UserId).Role.ShouldBe(ProjectRole.Developer);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-08")]
    [Theory]
    [InlineData(null, "developer", "email", "required")]
    [InlineData("", "developer", "email", "required")]
    [InlineData("not-an-address", "developer", "email", "invalid_format")]
    [InlineData("dan@example.com", null, "role", "required")]
    [InlineData("dan@example.com", "", "role", "required")]
    [InlineData("dan@example.com", "admin", "role", "invalid")]
    [InlineData("dan@example.com", "TeamLead", "role", "invalid")]
    [InlineData("dan@example.com", "team_lead", "role", "invalid")]
    [InlineData("dan@example.com", "1", "role", "invalid")]
    public void AddMember_Validation_ReportsCodes(string? email, string? role, string field, string code)
        => ValidationCodes(new AddMemberValidator(), new AddMemberCommand(Guid.NewGuid(), email, role), field).ShouldBe([code]);

    [Trait("UC", "UC-08")]
    [Fact]
    public void AddMember_Validation_TooLongEmail_IsReported()
    {
        var email = new string('a', 250) + "@example.com";

        ValidationCodes(new AddMemberValidator(), new AddMemberCommand(Guid.NewGuid(), email, "developer"), "email").ShouldBe(["too_long"]);
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public void AddMember_Validation_ValidInput_HasNoErrors()
        => new AddMemberValidator().Validate(new AddMemberCommand(Guid.NewGuid(), " Dan@Example.com ", "teamLead")).IsValid.ShouldBeTrue();

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task ChangeMemberRole_Promote_ChangesTheRoleAndAudits()
    {
        var (world, project) = LedProject();
        var dan = world.AddUserAsMember(project, "dan@example.com", ProjectRole.Developer);

        var result = await world.ChangeMemberRole().HandleAsync(new ChangeMemberRoleCommand(project.Id, dan.Id, "teamLead"), Ct);

        result.Value.Role.ShouldBe(ProjectRole.TeamLead);
        project.Members.Single(member => member.UserId == dan.Id).Role.ShouldBe(ProjectRole.TeamLead);
        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.MemberRoleChanged);
        record.TargetType.ShouldBe("user");
        record.TargetId.ShouldBe(dan.Id.ToString());
        record.Details!.ShouldBe(new Dictionary<string, object?> { ["from"] = "developer", ["to"] = "teamLead" });
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task ChangeMemberRole_SameRole_IsSuccessWithoutAudit()
    {
        var (world, project) = LedProject();
        var dan = world.AddUserAsMember(project, "dan@example.com", ProjectRole.Developer);

        var result = await world.ChangeMemberRole().HandleAsync(new ChangeMemberRoleCommand(project.Id, dan.Id, "developer"), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Role.ShouldBe(ProjectRole.Developer);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task ChangeMemberRole_NotAMember_IsNotFound()
    {
        var (world, project) = LedProject();

        var result = await world.ChangeMemberRole().HandleAsync(new ChangeMemberRoleCommand(project.Id, Guid.NewGuid(), "developer"), Ct);

        result.Error!.Code.ShouldBe("member.not_found");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task ChangeMemberRole_LoweringTheLastTeamLead_IsAConflict()
    {
        var (world, project) = LedProject();
        world.AddUserAsMember(project, "dan@example.com", ProjectRole.Developer);

        var result = await world.ChangeMemberRole().HandleAsync(new ChangeMemberRoleCommand(project.Id, world.UserId, "developer"), Ct);

        result.Error!.Code.ShouldBe("member.last_team_lead");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        project.Members.Single(member => member.UserId == world.UserId).Role.ShouldBe(ProjectRole.TeamLead);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task ChangeMemberRole_LoweringATeamLeadWhenAnotherStays_Succeeds()
    {
        var (world, project) = LedProject();
        world.AddUserAsMember(project, "bob@example.com", ProjectRole.TeamLead, "Bob");
        var lead = world.Identity.AddUser("me@example.com", "password-123456", "Me");
        project.AddMember(lead.Id, ProjectRole.TeamLead, world.UserId, world.Time.GetUtcNow());

        var result = await world.ChangeMemberRole().HandleAsync(new ChangeMemberRoleCommand(project.Id, lead.Id, "developer"), Ct);

        result.IsSuccess.ShouldBeTrue();
        project.Members.Count(member => member.Role == ProjectRole.TeamLead).ShouldBe(2);
    }

    [Trait("UC", "UC-08")]
    [Theory]
    [InlineData(null, "required")]
    [InlineData("", "required")]
    [InlineData("owner", "invalid")]
    [InlineData("TeamLead", "invalid")]
    public void ChangeMemberRole_Validation_ReportsCodes(string? role, string code)
        => ValidationCodes(new ChangeMemberRoleValidator(), new ChangeMemberRoleCommand(Guid.NewGuid(), Guid.NewGuid(), role), "role").ShouldBe([code]);

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task RemoveMember_Developer_RemovesAndAudits_KeepsTheRest()
    {
        var (world, project) = LedProject();
        var dan = world.AddUserAsMember(project, "dan@example.com", ProjectRole.Developer);

        var result = await world.RemoveMember().HandleAsync(new RemoveMemberCommand(project.Id, dan.Id), Ct);

        result.IsSuccess.ShouldBeTrue();
        project.Members.Select(member => member.UserId).ShouldBe([world.UserId]);
        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.MemberRemoved);
        record.TargetId.ShouldBe(dan.Id.ToString());
        record.Details!.ShouldBe(new Dictionary<string, object?> { ["role"] = "developer" });
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task RemoveMember_NotAMember_IsNotFound()
    {
        var (world, project) = LedProject();

        var result = await world.RemoveMember().HandleAsync(new RemoveMemberCommand(project.Id, Guid.NewGuid()), Ct);

        result.Error!.Code.ShouldBe("member.not_found");
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task RemoveMember_TheLastTeamLead_IsAConflict()
    {
        var (world, project) = LedProject();
        world.AddUserAsMember(project, "dan@example.com", ProjectRole.Developer);

        var result = await world.RemoveMember().HandleAsync(new RemoveMemberCommand(project.Id, world.UserId), Ct);

        result.Error!.Code.ShouldBe("member.last_team_lead");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        project.Members.Count.ShouldBe(2);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-08")]
    [Fact]
    public async Task RemoveMember_ATeamLeadRemovingThemselves_WorksWhenAnotherTeamLeadStays()
    {
        var (world, project) = LedProject();
        var bob = world.AddUserAsMember(project, "bob@example.com", ProjectRole.TeamLead, "Bob");

        var result = await world.RemoveMember().HandleAsync(new RemoveMemberCommand(project.Id, world.UserId), Ct);

        result.IsSuccess.ShouldBeTrue();
        project.Members.Select(member => member.UserId).ShouldBe([bob.Id]);
        world.Audit.Records.Single().Details!["role"].ShouldBe("teamLead");
    }

    // ---- 5. forecast parameters

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task UpdateForecastParameters_PartialBody_ChangesOnlyThoseKeys()
    {
        var (world, project) = LedProject();
        var before = project.ForecastParameters;
        var indexBefore = project.IndexVersion;

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"nCl":12,"nMin":30}""")), Ct);

        result.IsSuccess.ShouldBeTrue();
        project.ForecastParameters.ShouldBe(before with { NCl = 12, NMin = 30 });
        project.IndexVersion.ShouldBe(indexBefore + 1);
        result.Value.NCl.ShouldBe(12);
        result.Value.NMin.ShouldBe(30);
        result.Value.WMax.ShouldBe(before.WMax);
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task UpdateForecastParameters_Audit_ListsOnlyTheKeysThatReallyChanged()
    {
        var (world, project) = LedProject();

        // nMin is sent with the value it already has: not a change.
        await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"nCl":12,"nMin":5}""")), Ct);

        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.ParametersChanged);
        record.ProjectId.ShouldBe(project.Id);
        Serialize(record.Details).ShouldBe("""{"changes":[{"key":"nCl","from":10,"to":12}]}""");
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task UpdateForecastParameters_TheTextMode_IsAuditedAsItsName()
    {
        var (world, project) = LedProject();
        world.Concepts.IsConfigured = true;

        await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"textMode":"claude"}""")), Ct);

        Serialize(world.Audit.Records.Single().Details).ShouldBe("""{"changes":[{"key":"textMode","from":"words","to":"claude"}]}""");
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task UpdateForecastParameters_TheWeights_AreChangedTogether()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"alphaText":1,"alphaLabels":0,"alphaArea":0}""")), Ct);

        result.IsSuccess.ShouldBeTrue();
        project.ForecastParameters.ShouldBe(ForecastParameters.Default with { AlphaText = 1, AlphaLabels = 0, AlphaArea = 0 });
        Serialize(world.Audit.Records.Single().Details).ShouldBe(
            """{"changes":[{"key":"alphaText","from":0.6,"to":1},{"key":"alphaLabels","from":0.2,"to":0},{"key":"alphaArea","from":0.2,"to":0}]}""");
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task UpdateForecastParameters_UnknownKey_IsReported_AndNothingIsApplied()
    {
        var (world, project) = LedProject();
        var before = project.ForecastParameters;

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"foo":1,"nCl":12}""")), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        Flatten(result.Error).ShouldBe(["foo=unknown"]);
        project.ForecastParameters.ShouldBe(before, "nothing is applied unless the whole body is valid");
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-09")]
    [Theory]
    [InlineData("""{"nCl":"5"}""", "nCl", "invalid")]
    [InlineData("""{"nCl":5.5}""", "nCl", "invalid")]
    [InlineData("""{"nCl":null}""", "nCl", "invalid")]
    [InlineData("""{"nCl":true}""", "nCl", "invalid")]
    [InlineData("""{"nCl":99999999999}""", "nCl", "invalid")]
    [InlineData("""{"sMin":"x"}""", "sMin", "invalid")]
    [InlineData("""{"seed":1.5}""", "seed", "invalid")]
    [InlineData("""{"seed":"x"}""", "seed", "invalid")]
    [InlineData("""{"textMode":"Claude"}""", "textMode", "invalid")]
    [InlineData("""{"K":5}""", "K", "unknown")]
    [InlineData("""{"omega":{"text":2}}""", "omega", "unknown")]
    [InlineData("""{"tauDays":365}""", "tauDays", "unknown")]
    public async Task UpdateForecastParameters_WrongTypeOrKey_IsReportedOnItsField(string body, string field, string code)
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch(body)), Ct);

        Fields(result.Error!)[field].ShouldBe([code]);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-09")]
    [Theory]
    [InlineData("""{"nMin":501}""", "nMin", "out_of_range")]
    [InlineData("""{"nCl":3}""", "nCl", "out_of_range")]
    [InlineData("""{"sMin":1.5}""", "sMin", "out_of_range")]
    [InlineData("""{"riskMediumFrom":0.7,"riskHighFrom":0.6}""", "riskMediumFrom", "must_be_less_than_high")]
    [InlineData("""{"riskMediumFrom":0.7}""", "riskMediumFrom", "must_be_less_than_high")]
    [InlineData("""{"alphaText":0.7}""", "alphaText", "must_sum_to_one")]
    [InlineData("""{"alphaText":1.2,"alphaLabels":0,"alphaArea":0}""", "alphaText", "out_of_range")]
    [InlineData("""{"trustHighN":0}""", "trustHighN", "out_of_range")]
    public async Task UpdateForecastParameters_Bounds_IncludingCrossFieldRulesAgainstTheStoredValues(string body, string field, string code)
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch(body)), Ct);

        Fields(result.Error!)[field].ShouldContain(code);
        world.Audit.Records.ShouldBeEmpty();
        project.ForecastParameters.ShouldBe(ForecastParameters.Default);
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task UpdateForecastParameters_AllProblemsComeTogether()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(
                project.Id,
                Patch("""{"foo":1,"nCl":"x","nMin":501,"riskMediumFrom":0.7,"riskHighFrom":0.6,"sMin":-1}""")),
            Ct);

        Flatten(result.Error!).ShouldBe(
        [
            "foo=unknown",
            "nCl=invalid",
            "nMin=out_of_range",
            "riskMediumFrom=must_be_less_than_high",
            "sMin=out_of_range",
        ]);
    }

    [Trait("UC", "UC-09")]
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"nCl":10}""")]
    [InlineData("""{"sMin":0.2,"seed":42,"textMode":"words"}""")]
    public async Task UpdateForecastParameters_NothingChanged_NoVersionNoAudit(string body)
    {
        var (world, project) = LedProject();
        var (indexVersion, updatedAt) = (project.IndexVersion, project.UpdatedAt);
        world.Time.Advance(TimeSpan.FromHours(1));

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch(body)), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.NCl.ShouldBe(10);
        (project.IndexVersion, project.UpdatedAt).ShouldBe((indexVersion, updatedAt));
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task UpdateForecastParameters_NoBody_IsAnEmptyPatch()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, null), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task UpdateForecastParameters_ThePrivacyThreshold_IsStoredToo()
    {
        var (world, project) = LedProject();

        await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"kMinGroup":5,"epsBorder":0.1,"analogsShown":20}""")), Ct);

        project.ForecastParameters.ShouldSatisfyAllConditions(
            p => p.KMinGroup.ShouldBe(5),
            p => p.EpsBorder.ShouldBe(0.1),
            p => p.AnalogsShown.ShouldBe(20));
    }

    // ---- 6. the journal

    [Trait("UC", "UC-09")]
    [Theory]
    [InlineData("prediction.created")]
    [InlineData("prediction.recalculated")]
    [InlineData("analog.excluded")]
    [InlineData("tracker_link.confirmed")]
    [InlineData("nonsense")]
    [InlineData("")]
    public void ListAuditEntries_Validation_ActionOutsideTheWhiteList_IsInvalid(string action)
        => ValidationCodes(new ListAuditEntriesValidator(), new ListAuditEntriesQuery(Guid.NewGuid(), 1, 20, action, null, null), "action").ShouldBe(["invalid"]);

    [Trait("UC", "UC-09")]
    [Fact]
    public void ListAuditEntries_Validation_EveryVisibleActionIsAccepted_AndPagingIsChecked()
    {
        var validator = new ListAuditEntriesValidator();

        foreach (var action in AuditVisibility.ProjectActions)
        {
            validator.Validate(new ListAuditEntriesQuery(Guid.NewGuid(), 1, 20, action, null, null)).IsValid.ShouldBeTrue(action);
        }

        ValidationCodes(validator, new ListAuditEntriesQuery(Guid.NewGuid(), 0, 20, null, null, null), "page").ShouldBe(["out_of_range"]);
        ValidationCodes(validator, new ListAuditEntriesQuery(Guid.NewGuid(), 1, 101, null, null, null), "pageSize").ShouldBe(["out_of_range"]);
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public void AuditVisibility_IsExactlyTheAdministrativeActions_AndHidesEverythingPrivate()
    {
        AuditVisibility.ProjectActions.ShouldBe(
            [
                "project.created", "project.deleted", "complexity_mapping.changed",
                "parameters.changed", "member.added", "member.role_changed", "member.removed", "sync.requested", "sync.schedule_changed",
            ],
            ignoreOrder: true);
        AuditVisibility.ProjectActions.ShouldAllBe(action => AuditActions.All.Contains(action));
        AuditVisibility.ProjectActions.ShouldNotContain(action => action.StartsWith("prediction.") || action.StartsWith("analog.") || action.StartsWith("tracker_link."));
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task ListAuditEntries_NeverReturnsPredictionAnalogOrTrackerLinkEntries_EvenIfTheyAreStored()
    {
        var (world, project) = LedProject();
        var at = world.Time.GetUtcNow();
        foreach (var action in AuditActions.All)
        {
            world.AuditQueries.Stored.Add((project.Id, action, at, world.UserId));
        }

        var result = await world.ListAuditEntries().HandleAsync(new ListAuditEntriesQuery(project.Id, 1, 100, null, null, null), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.AuditQueries.LastActions.ShouldBe(AuditVisibility.ProjectActions);
        result.Value.Items.Select(entry => entry.Action).ShouldBe(AuditVisibility.ProjectActions, ignoreOrder: true);
        result.Value.Items.ShouldNotContain(entry => entry.Action.StartsWith("prediction.") || entry.Action.StartsWith("analog.") || entry.Action.StartsWith("tracker_link."));
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task ListAuditEntries_PassesTheFiltersAndPaging()
    {
        var (world, project) = LedProject();
        var now = world.Time.GetUtcNow();
        world.AuditQueries.Stored.Add((project.Id, AuditActions.MemberAdded, now.AddDays(-2), world.UserId));
        world.AuditQueries.Stored.Add((project.Id, AuditActions.MemberAdded, now.AddDays(-1), world.UserId));
        world.AuditQueries.Stored.Add((project.Id, AuditActions.ParametersChanged, now, world.UserId));
        world.AuditQueries.Stored.Add((Guid.NewGuid(), AuditActions.MemberAdded, now, world.UserId));

        var members = await world.ListAuditEntries().HandleAsync(new ListAuditEntriesQuery(project.Id, 1, 20, AuditActions.MemberAdded, null, null), Ct);
        var window = await world.ListAuditEntries().HandleAsync(new ListAuditEntriesQuery(project.Id, 1, 20, null, now.AddDays(-1), now), Ct);
        var page2 = await world.ListAuditEntries().HandleAsync(new ListAuditEntriesQuery(project.Id, 2, 2, null, null, null), Ct);

        members.Value.TotalCount.ShouldBe(2);
        window.Value.Items.Select(entry => entry.Action).ShouldBe([AuditActions.MemberAdded], "from is inclusive, to is exclusive");
        page2.Value.ShouldSatisfyAllConditions(
            page => page.TotalCount.ShouldBe(3),
            page => page.Items.Count.ShouldBe(1),
            page => page.Page.ShouldBe(2));
    }

    // ---- 7. deleting the project

    [Trait("UC", "UC-09")]
    [Theory]
    [InlineData("DEMO")]
    [InlineData("demo")]
    [InlineData("Demo")]
    [InlineData("  DEMO ")]
    public async Task DeleteProject_ConfirmKeyIsComparedWithoutRegardToCase(string confirmKey)
    {
        var (world, project) = LedProject();

        var result = await world.DeleteProject().HandleAsync(new DeleteProjectCommand(project.Id, confirmKey), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.Projects.DeletedWithData.ShouldBe([project.Id]);
    }

    [Trait("UC", "UC-09")]
    [Theory]
    [InlineData("OTHER")]
    [InlineData("DEM")]
    [InlineData("DEMOO")]
    public async Task DeleteProject_WrongKey_IsAValidationErrorAndDeletesNothing(string confirmKey)
    {
        var (world, project) = LedProject();

        var result = await world.DeleteProject().HandleAsync(new DeleteProjectCommand(project.Id, confirmKey), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        Flatten(result.Error).ShouldBe(["confirmKey=mismatch"]);
        world.Projects.DeletedWithData.ShouldBeEmpty();
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-09")]
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void DeleteProject_Validation_MissingKey_IsRequired(string? confirmKey)
        => ValidationCodes(new DeleteProjectValidator(), new DeleteProjectCommand(Guid.NewGuid(), confirmKey), "confirmKey").ShouldBe(["required"]);

    [Trait("UC", "UC-09")]
    [Theory]
    [InlineData(SyncStatus.Queued)]
    [InlineData(SyncStatus.Running)]
    public async Task DeleteProject_ActiveRun_IsAConflict_AndDeletesNothing(SyncStatus status)
    {
        var (world, project) = LedProject();
        var run = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, world.Time.GetUtcNow());
        if (status == SyncStatus.Running)
        {
            run.Start(world.Time.GetUtcNow(), null);
        }

        world.SyncRuns.Add(run);

        var result = await world.DeleteProject().HandleAsync(new DeleteProjectCommand(project.Id, "DEMO"), Ct);

        result.Error!.Code.ShouldBe("sync.already_running");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        world.Projects.DeletedWithData.ShouldBeEmpty();
        world.Audit.Records.ShouldBeEmpty();
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task DeleteProject_ARunThatDiedLongAgo_DoesNotBlock()
    {
        var (world, project) = LedProject();
        world.SyncRuns.Add(SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, world.Time.GetUtcNow().AddHours(-3)));

        var result = await world.DeleteProject().HandleAsync(new DeleteProjectCommand(project.Id, "DEMO"), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.SyncRuns.Items.Single().Status.ShouldBe(SyncStatus.Failed);
        world.Projects.DeletedWithData.ShouldBe([project.Id]);
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task DeleteProject_FinishedRuns_DoNotBlock()
    {
        var (world, project) = LedProject();
        var run = SyncRun.Queue(project.Id, SyncKind.Full, world.UserId, world.Time.GetUtcNow());
        run.Start(world.Time.GetUtcNow(), null);
        run.Fail(world.Time.GetUtcNow(), "tracker.unavailable", "x");
        world.SyncRuns.Add(run);

        var result = await world.DeleteProject().HandleAsync(new DeleteProjectCommand(project.Id, "DEMO"), Ct);

        result.IsSuccess.ShouldBeTrue();
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task DeleteProject_DeletesFirstThenAudits_InTheSameUnitOfWork()
    {
        var (world, project) = LedProject();
        var journal = new List<string>();
        world.Projects.Journal = journal;
        world.Audit.Journal = journal;
        world.Projects.DeletedIssueCount = 715;

        var result = await world.DeleteProject().HandleAsync(new DeleteProjectCommand(project.Id, "DEMO"), Ct);

        result.IsSuccess.ShouldBeTrue();
        journal.ShouldBe(["delete", "audit:project.deleted"]);
        var record = world.Audit.Records.Single();
        record.ShouldSatisfyAllConditions(
            r => r.Action.ShouldBe(AuditActions.ProjectDeleted),
            r => r.ProjectId.ShouldBe(project.Id),
            r => r.TargetType.ShouldBe("project"),
            r => r.TargetId.ShouldBe(project.Id.ToString()));
        Serialize(record.Details).ShouldBe("""{"externalKey":"DEMO","issueCount":715}""");
    }

    [Trait("UC", "UC-09")]
    [Fact]
    public async Task DeleteProject_ADeveloperWhoKnowsTheKey_IsStillForbidden()
    {
        var world = new TrackerWorld();
        var lead = Guid.NewGuid();
        var project = world.AddProject(world.AddConnection(), author: lead);
        project.AddMember(world.UserId, ProjectRole.Developer, lead, world.Time.GetUtcNow());

        var result = await world.DeleteProject().HandleAsync(new DeleteProjectCommand(project.Id, "DEMO"), Ct);

        result.Error!.Code.ShouldBe("project.team_lead_required");
        world.Projects.DeletedWithData.ShouldBeEmpty();
    }
}
