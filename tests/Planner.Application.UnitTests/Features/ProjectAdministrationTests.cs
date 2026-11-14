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
        "updateComplexityMapping", "getForecastParameters", "updateForecastParameters", "listAuditEntries", "deleteProject",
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
            "updateComplexityMapping" => await world.UpdateComplexityMapping().HandleAsync(
                new UpdateComplexityMappingCommand(id, [new ComplexityRuleInput(0, 1, 2)]), ct),
            "getForecastParameters" => await world.GetForecastParameters().HandleAsync(new GetForecastParametersQuery(id), ct),
            "updateForecastParameters" => await world.UpdateForecastParameters().HandleAsync(
                new UpdateForecastParametersCommand(id, Patch("""{"k":5}""")), ct),
            "listAuditEntries" => await world.ListAuditEntries().HandleAsync(new ListAuditEntriesQuery(id, 1, 20, null, null, null), ct),
            "deleteProject" => await world.DeleteProject().HandleAsync(new DeleteProjectCommand(id, "DEMO"), ct),
            _ => throw new ArgumentOutOfRangeException(nameof(function)),
        };
    }

    [Theory]
    [MemberData(nameof(Functions))]
    public async Task EveryFunction_Developer_IsForbiddenAndChangesNothing(string function)
    {
        var world = new TrackerWorld();
        var lead = Guid.NewGuid();
        var project = world.AddProject(world.AddConnection(), author: lead);
        project.AddMember(world.UserId, ProjectRole.Developer, lead, world.Time.GetUtcNow());
        var versions = (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion);

        var result = await Invoke(function, world, project, Ct);

        result.Error!.Code.ShouldBe("project.team_lead_required");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        world.Audit.Records.ShouldBeEmpty();
        world.Projects.DeletedWithData.ShouldBeEmpty();
        world.Identity.EmailLookups.ShouldBeEmpty();
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe(versions);
    }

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

    [Fact]
    public async Task AddMember_AsTeamLead_IsAccepted()
    {
        var (world, project) = LedProject();
        world.Identity.AddUser("dan@example.com", "password-123456", "Dan");

        var result = await world.AddMember().HandleAsync(new AddMemberCommand(project.Id, "dan@example.com", "teamLead"), Ct);

        result.Value.Role.ShouldBe(ProjectRole.TeamLead);
        world.Audit.Records.Single().Details!["role"].ShouldBe("teamLead");
    }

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

    [Fact]
    public async Task AddMember_InactiveUser_IsUserNotFound()
    {
        var (world, project) = LedProject();
        world.Identity.AddUser("gone@example.com", "password-123456", "Gone", isActive: false);

        var result = await world.AddMember().HandleAsync(new AddMemberCommand(project.Id, "gone@example.com", "developer"), Ct);

        result.Error!.Code.ShouldBe("member.user_not_found");
        project.Members.Count.ShouldBe(1);
    }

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

    [Fact]
    public void AddMember_Validation_TooLongEmail_IsReported()
    {
        var email = new string('a', 250) + "@example.com";

        ValidationCodes(new AddMemberValidator(), new AddMemberCommand(Guid.NewGuid(), email, "developer"), "email").ShouldBe(["too_long"]);
    }

    [Fact]
    public void AddMember_Validation_ValidInput_HasNoErrors()
        => new AddMemberValidator().Validate(new AddMemberCommand(Guid.NewGuid(), " Dan@Example.com ", "teamLead")).IsValid.ShouldBeTrue();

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

    [Fact]
    public async Task ChangeMemberRole_NotAMember_IsNotFound()
    {
        var (world, project) = LedProject();

        var result = await world.ChangeMemberRole().HandleAsync(new ChangeMemberRoleCommand(project.Id, Guid.NewGuid(), "developer"), Ct);

        result.Error!.Code.ShouldBe("member.not_found");
        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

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

    [Theory]
    [InlineData(null, "required")]
    [InlineData("", "required")]
    [InlineData("owner", "invalid")]
    [InlineData("TeamLead", "invalid")]
    public void ChangeMemberRole_Validation_ReportsCodes(string? role, string code)
        => ValidationCodes(new ChangeMemberRoleValidator(), new ChangeMemberRoleCommand(Guid.NewGuid(), Guid.NewGuid(), role), "role").ShouldBe([code]);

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

    [Fact]
    public async Task RemoveMember_NotAMember_IsNotFound()
    {
        var (world, project) = LedProject();

        var result = await world.RemoveMember().HandleAsync(new RemoveMemberCommand(project.Id, Guid.NewGuid()), Ct);

        result.Error!.Code.ShouldBe("member.not_found");
        world.Audit.Records.ShouldBeEmpty();
    }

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

    // ---- 4. complexity mapping

    [Fact]
    public void UpdateComplexityMapping_Validation_EmptyOrMissingList_IsRequired()
    {
        var validator = new UpdateComplexityMappingValidator();

        ValidationCodes(validator, new UpdateComplexityMappingCommand(Guid.NewGuid(), null), "rules").ShouldBe(["required"]);
        ValidationCodes(validator, new UpdateComplexityMappingCommand(Guid.NewGuid(), []), "rules").ShouldBe(["required"]);
    }

    [Fact]
    public void UpdateComplexityMapping_Validation_FiftyRulesPass_FiftyOneAreTooMany()
    {
        var validator = new UpdateComplexityMappingValidator();
        ComplexityRuleInput[] Rules(int count) => [.. Enumerable.Range(0, count).Select(i => new ComplexityRuleInput(i * 2, i * 2 + 1, 1 + i % 10))];

        validator.Validate(new UpdateComplexityMappingCommand(Guid.NewGuid(), Rules(50))).IsValid.ShouldBeTrue();
        ValidationCodes(validator, new UpdateComplexityMappingCommand(Guid.NewGuid(), Rules(51)), "rules").ShouldBe(["too_many"]);
    }

    [Fact]
    public void UpdateComplexityMapping_Validation_MissingPartsOfARule_AreInvalid()
    {
        var validator = new UpdateComplexityMappingValidator();

        ValidationCodes(validator, new UpdateComplexityMappingCommand(Guid.NewGuid(), [new ComplexityRuleInput(null, 1, 2)]), "rules").ShouldBe(["invalid"]);
        ValidationCodes(validator, new UpdateComplexityMappingCommand(Guid.NewGuid(), [new ComplexityRuleInput(0, 1, null)]), "rules").ShouldBe(["invalid"]);
    }

    [Theory]
    [InlineData(0, 2, 1, 2, 3, 2, "overlap")]
    [InlineData(0, 2, 1, 1, 3, 2, "overlap")]
    [InlineData(1, 2, 11, 5, 6, 3, "out_of_range")]
    [InlineData(1, 2, 0, 5, 6, 3, "out_of_range")]
    [InlineData(3, 2, 1, 5, 6, 3, "invalid")]
    [InlineData(-1, 2, 1, 5, 6, 3, "out_of_range")]
    public async Task UpdateComplexityMapping_DomainRules_AreReportedOnTheRulesField(
        int from1, int to1, int level1, int from2, int to2, int level2, string code)
    {
        var (world, project) = LedProject();

        var result = await world.UpdateComplexityMapping().HandleAsync(
            new UpdateComplexityMappingCommand(
                project.Id,
                [new ComplexityRuleInput(from1, to1, level1), new ComplexityRuleInput(from2, to2, level2)]),
            Ct);

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        Fields(result.Error)["rules"].ShouldContain(code);
        project.ComplexityMappingVersion.ShouldBe(0);
        world.Audit.Records.ShouldBeEmpty();
        world.UnitOfWork.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task UpdateComplexityMapping_GapsAreAllowed_AndTheMappingIsManual()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateComplexityMapping().HandleAsync(
            new UpdateComplexityMappingCommand(
                project.Id,
                [new ComplexityRuleInput(5, 8, 7), new ComplexityRuleInput(0, 1, 2), new ComplexityRuleInput(2, 2, 4)]),
            Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Source.ShouldBe(ComplexitySource.Manual);
        result.Value.BuiltAt.ShouldBe(world.Time.GetUtcNow());
        result.Value.Version.ShouldBe(1);
        result.Value.Rules.Select(rule => (rule.From, rule.To, rule.Level)).ShouldBe([(0m, 1m, 2), (2m, 2m, 4), (5m, 8m, 7)]);
        project.ComplexityMapping.Map(3).ShouldBeNull("3 is in the gap");
        project.ComplexityMapping.Map(6).ShouldBe(7);
    }

    [Fact]
    public async Task UpdateComplexityMapping_Change_RaisesVersionsAuditsCountsOnly_AndRecomputesOnceAfterTheCommit()
    {
        var (world, project) = LedProject();
        var indexBefore = project.IndexVersion;
        var mappingBefore = project.MappingVersion;
        var command = new UpdateComplexityMappingCommand(project.Id, [new ComplexityRuleInput(0, 1, 2), new ComplexityRuleInput(2, 5, 6)]);

        var result = await world.UpdateComplexityMapping().HandleAsync(command, Ct);

        result.IsSuccess.ShouldBeTrue();
        project.ComplexityMappingVersion.ShouldBe(1);
        project.IndexVersion.ShouldBe(indexBefore + 1);
        project.MappingVersion.ShouldBe(mappingBefore, "active time does not depend on the complexity mapping");

        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.ComplexityMappingChanged);
        record.ProjectId.ShouldBe(project.Id);
        var details = Serialize(record.Details);
        details.ShouldBe("""{"before":{"ruleCount":0,"source":"auto"},"after":{"ruleCount":2,"source":"manual"}}""");
        details.ShouldNotContain("level");

        world.Recompute.Requests.ShouldBeEmpty("a recompute is requested only once the change is committed");
        await world.UnitOfWork.CommitAsync(Ct);
        world.Recompute.Requests.ShouldBe([project.Id]);
    }

    [Fact]
    public async Task UpdateComplexityMapping_RolledBack_NeverRequestsARecompute()
    {
        var (world, project) = LedProject();
        var handler = world.UpdateComplexityMapping();

        await world.UnitOfWork.ExecuteAsync<Unit>(
            async token =>
            {
                await handler.HandleAsync(new UpdateComplexityMappingCommand(project.Id, [new ComplexityRuleInput(0, 1, 2)]), token);
                return Error.Conflict("common.concurrency_conflict");
            },
            Ct);

        world.Recompute.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task UpdateComplexityMapping_SameRulesAgain_ChangesNothing()
    {
        var (world, project) = LedProject();
        var command = new UpdateComplexityMappingCommand(project.Id, [new ComplexityRuleInput(0, 1, 2), new ComplexityRuleInput(2, 5, 6)]);
        await world.UpdateComplexityMapping().HandleAsync(command, Ct);
        await world.UnitOfWork.CommitAsync(Ct);
        var (complexityVersion, indexVersion, updatedAt) = (project.ComplexityMappingVersion, project.IndexVersion, project.UpdatedAt);
        world.Time.Advance(TimeSpan.FromHours(1));

        // The same rules in another order are still the same rules.
        var again = new UpdateComplexityMappingCommand(project.Id, [new ComplexityRuleInput(2, 5, 6), new ComplexityRuleInput(0, 1, 2)]);
        var result = await world.UpdateComplexityMapping().HandleAsync(again, Ct);
        await world.UnitOfWork.CommitAsync(Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Version.ShouldBe(complexityVersion);
        (project.ComplexityMappingVersion, project.IndexVersion, project.UpdatedAt).ShouldBe((complexityVersion, indexVersion, updatedAt));
        world.Audit.Records.Count.ShouldBe(1);
        world.Recompute.Requests.Count.ShouldBe(1);
    }

    // ---- 5. forecast parameters

    [Fact]
    public async Task UpdateForecastParameters_PartialBody_ChangesOnlyThoseKeys()
    {
        var (world, project) = LedProject();
        var before = project.ForecastParameters;
        var indexBefore = project.IndexVersion;

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"k":5,"nMin":30}""")), Ct);

        result.IsSuccess.ShouldBeTrue();
        project.ForecastParameters.ShouldBe(before with { K = 5, NMin = 30 });
        project.IndexVersion.ShouldBe(indexBefore + 1);
        project.MappingVersion.ShouldBe(1);
        result.Value.K.ShouldBe(5);
        result.Value.NMin.ShouldBe(30);
        result.Value.WMax.ShouldBe(before.WMax);
        result.Value.ActiveInCurrentEngine.ShouldBe(["k", "nMin", "wMax", "omega", "riskMediumFrom", "riskHighFrom"]);
    }

    [Fact]
    public async Task UpdateForecastParameters_Audit_ListsOnlyTheKeysThatReallyChanged()
    {
        var (world, project) = LedProject();

        // nMin is sent with the value it already has: not a change.
        await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"k":5,"nMin":20}""")), Ct);

        var record = world.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.ParametersChanged);
        record.ProjectId.ShouldBe(project.Id);
        Serialize(record.Details).ShouldBe("""{"changes":[{"key":"k","from":10,"to":5}]}""");
    }

    [Fact]
    public async Task UpdateForecastParameters_NestedOmega_MergesByKey()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"omega":{"text":0}}""")), Ct);

        result.IsSuccess.ShouldBeTrue();
        project.ForecastParameters.Omega.ShouldBe(new Omega(Type: 1, Labels: 1, Components: 1, Complexity: 1, Text: 0));
        Serialize(world.Audit.Records.Single().Details).ShouldBe("""{"changes":[{"key":"omega.text","from":2,"to":0}]}""");
    }

    [Fact]
    public async Task UpdateForecastParameters_TauDaysNull_MeansNoDecay_WhileAnAbsentKeyKeepsTheValue()
    {
        var (world, project) = LedProject();

        await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"k":6}""")), Ct);
        project.ForecastParameters.TauDays.ShouldBe(365, "tauDays was not in the body");

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"tauDays":null}""")), Ct);

        result.IsSuccess.ShouldBeTrue();
        project.ForecastParameters.TauDays.ShouldBeNull();
        result.Value.TauDays.ShouldBeNull();
        Serialize(world.Audit.Records.Last().Details).ShouldBe("""{"changes":[{"key":"tauDays","from":365,"to":null}]}""");

        // And back to a finite value.
        await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch("""{"tauDays":7}""")), Ct);
        project.ForecastParameters.TauDays.ShouldBe(7);
    }

    [Fact]
    public async Task UpdateForecastParameters_UnknownKey_IsReported_AndNothingIsApplied()
    {
        var (world, project) = LedProject();
        var before = project.ForecastParameters;

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"foo":1,"k":5}""")), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        Flatten(result.Error).ShouldBe(["foo=unknown"]);
        project.ForecastParameters.ShouldBe(before, "nothing is applied unless the whole body is valid");
        world.Audit.Records.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"k":"5"}""", "k", "invalid")]
    [InlineData("""{"k":5.5}""", "k", "invalid")]
    [InlineData("""{"k":null}""", "k", "invalid")]
    [InlineData("""{"k":true}""", "k", "invalid")]
    [InlineData("""{"k":99999999999}""", "k", "invalid")]
    [InlineData("""{"kappa":"x"}""", "kappa", "invalid")]
    [InlineData("""{"tauDays":"x"}""", "tauDays", "invalid")]
    [InlineData("""{"tauDays":1.5}""", "tauDays", "invalid")]
    [InlineData("""{"omega":null}""", "omega", "invalid")]
    [InlineData("""{"omega":5}""", "omega", "invalid")]
    [InlineData("""{"omega":{"text":"x"}}""", "omega.text", "invalid")]
    [InlineData("""{"omega":{"foo":1}}""", "omega.foo", "unknown")]
    [InlineData("""{"K":5}""", "K", "unknown")]
    public async Task UpdateForecastParameters_WrongTypeOrKey_IsReportedOnItsField(string body, string field, string code)
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch(body)), Ct);

        Fields(result.Error!)[field].ShouldBe([code]);
        world.Audit.Records.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"nMin":501}""", "nMin", "out_of_range")]
    [InlineData("""{"k":2}""", "k", "out_of_range")]
    [InlineData("""{"omega":{"type":0}}""", "omega.type", "out_of_range")]
    [InlineData("""{"riskMediumFrom":0.7,"riskHighFrom":0.6}""", "riskMediumFrom", "must_be_less_than_high")]
    [InlineData("""{"riskMediumFrom":0.7}""", "riskMediumFrom", "must_be_less_than_high")]
    [InlineData("""{"trustHighFrom":0.2}""", "trustMediumFrom", "must_be_less_than_high")]
    [InlineData("""{"calibrationMin":61}""", "calibrationMin", "must_not_exceed_window")]
    [InlineData("""{"calibrationWindow":15}""", "calibrationMin", "must_not_exceed_window")]
    [InlineData("""{"mcRuns":999}""", "mcRuns", "out_of_range")]
    public async Task UpdateForecastParameters_Bounds_IncludingCrossFieldRulesAgainstTheStoredValues(string body, string field, string code)
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch(body)), Ct);

        Fields(result.Error!)[field].ShouldContain(code);
        world.Audit.Records.ShouldBeEmpty();
        project.ForecastParameters.ShouldBe(ForecastParameters.Default);
    }

    [Fact]
    public async Task UpdateForecastParameters_AllProblemsComeTogether()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(
                project.Id,
                Patch("""{"foo":1,"k":"x","nMin":501,"riskMediumFrom":0.7,"riskHighFrom":0.6,"omega":{"text":-1,"bar":2}}""")),
            Ct);

        Flatten(result.Error!).ShouldBe(
        [
            "foo=unknown",
            "k=invalid",
            "nMin=out_of_range",
            "omega.bar=unknown",
            "omega.text=out_of_range",
            "riskMediumFrom=must_be_less_than_high",
        ]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"k":10}""")]
    [InlineData("""{"omega":{"text":2},"tauDays":365,"ridge":1e-9}""")]
    public async Task UpdateForecastParameters_NothingChanged_NoVersionNoAudit(string body)
    {
        var (world, project) = LedProject();
        var (indexVersion, updatedAt) = (project.IndexVersion, project.UpdatedAt);
        world.Time.Advance(TimeSpan.FromHours(1));

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, Patch(body)), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.K.ShouldBe(10);
        (project.IndexVersion, project.UpdatedAt).ShouldBe((indexVersion, updatedAt));
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task UpdateForecastParameters_NoBody_IsAnEmptyPatch()
    {
        var (world, project) = LedProject();

        var result = await world.UpdateForecastParameters().HandleAsync(new UpdateForecastParametersCommand(project.Id, null), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task UpdateForecastParameters_ReservedKeysAreStoredToo()
    {
        var (world, project) = LedProject();

        await world.UpdateForecastParameters().HandleAsync(
            new UpdateForecastParametersCommand(project.Id, Patch("""{"nominalCoverage":0.8,"lambda":0.5,"mcRuns":2000,"ridge":1e-6,"kMinGroup":5}""")), Ct);

        project.ForecastParameters.ShouldSatisfyAllConditions(
            p => p.NominalCoverage.ShouldBe(0.8),
            p => p.Lambda.ShouldBe(0.5),
            p => p.McRuns.ShouldBe(2000),
            p => p.Ridge.ShouldBe(1e-6),
            p => p.KMinGroup.ShouldBe(5));
    }

    // ---- 6. the journal

    [Theory]
    [InlineData("prediction.created")]
    [InlineData("prediction.recalculated")]
    [InlineData("analog.excluded")]
    [InlineData("tracker_link.confirmed")]
    [InlineData("nonsense")]
    [InlineData("")]
    public void ListAuditEntries_Validation_ActionOutsideTheWhiteList_IsInvalid(string action)
        => ValidationCodes(new ListAuditEntriesValidator(), new ListAuditEntriesQuery(Guid.NewGuid(), 1, 20, action, null, null), "action").ShouldBe(["invalid"]);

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

    [Fact]
    public void AuditVisibility_IsExactlyTheAdministrativeActions_AndHidesEverythingPrivate()
    {
        AuditVisibility.ProjectActions.ShouldBe(
            [
                "project.created", "project.deleted", "status_mapping.changed", "complexity_mapping.changed", "calendar.changed",
                "parameters.changed", "member.added", "member.role_changed", "member.removed", "sync.requested",
            ],
            ignoreOrder: true);
        AuditVisibility.ProjectActions.ShouldAllBe(action => AuditActions.All.Contains(action));
        AuditVisibility.ProjectActions.ShouldNotContain(action => action.StartsWith("prediction.") || action.StartsWith("analog.") || action.StartsWith("tracker_link."));
    }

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

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void DeleteProject_Validation_MissingKey_IsRequired(string? confirmKey)
        => ValidationCodes(new DeleteProjectValidator(), new DeleteProjectCommand(Guid.NewGuid(), confirmKey), "confirmKey").ShouldBe(["required"]);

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
