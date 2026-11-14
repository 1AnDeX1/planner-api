using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

public class ProjectTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddHours(1);

    private static readonly Guid Author = Ids.New();

    private static Project NewProject() => Project.Create(Ids.New(), "10001", "SCRUM", "Scrum project", Author, T0);

    private static Project WithStatuses(out ProjectStatus todo, out ProjectStatus doing)
    {
        var project = NewProject();
        todo = project.UpsertStatus("1", "To Do", TrackerCategory.ToDo, 0, true, StatusRole.NotCounted, T0);
        doing = project.UpsertStatus("2", "In Progress", TrackerCategory.InProgress, 1, true, StatusRole.InWork, T0);
        return project;
    }

    private static ForecastParameters ChangedParameters() => ForecastParameters.Default with { K = 12 };

    [Fact]
    public void Create_SetsDefaultsAndVersions()
    {
        var project = NewProject();

        project.Id.ShouldNotBe(Guid.Empty);
        project.WorkCalendar.ShouldBe(WorkCalendar.Default);
        project.ForecastParameters.ShouldBe(ForecastParameters.Default);
        project.EligibilitySettings.ShouldBe(EligibilitySettings.Default);
        project.ComplexityMapping.ShouldBe(ComplexityMapping.Empty);
        project.MappingVersion.ShouldBe(1);
        project.ComplexityMappingVersion.ShouldBe(0);
        project.IndexVersion.ShouldBe(1);
        project.CreatedAt.ShouldBe(T0);
        project.UpdatedAt.ShouldBe(T0);
        project.ArchivedAt.ShouldBeNull();
    }

    [Fact]
    public void Create_MakesAuthorTeamLead()
    {
        var project = NewProject();

        var member = project.Members.ShouldHaveSingleItem();
        member.UserId.ShouldBe(Author);
        member.Role.ShouldBe(ProjectRole.TeamLead);
        member.ProjectId.ShouldBe(project.Id);
    }

    [Fact]
    public void Create_WithEmptyName_Throws()
        => Should.Throw<DomainException>(() => Project.Create(Ids.New(), "1", "K", " ", Author, T0));

    [Fact]
    public void ChangeWorkCalendar_Changed_BumpsMappingAndIndexVersions()
    {
        var project = NewProject();
        var calendar = WorkCalendar.Create("Europe/Kyiv", [1, 2, 3, 4], [new WorkInterval(new TimeOnly(10, 0), new TimeOnly(18, 0))], []);

        var changed = project.ChangeWorkCalendar(calendar, T1);

        changed.ShouldBeTrue();
        project.WorkCalendar.ShouldBe(calendar);
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((2, 0, 2));
        project.UpdatedAt.ShouldBe(T1);
    }

    [Fact]
    public void ChangeWorkCalendar_SameValue_ChangesNothing()
    {
        var project = NewProject();

        var changed = project.ChangeWorkCalendar(WorkCalendar.Default, T1);

        changed.ShouldBeFalse();
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((1, 0, 1));
        project.UpdatedAt.ShouldBe(T0);
    }

    [Fact]
    public void ApplyStatusRoles_RoleChanged_BumpsMappingAndIndexVersionsAndConfirms()
    {
        var project = WithStatuses(out var todo, out var doing);

        var changed = project.ApplyStatusRoles(
            new Dictionary<Guid, StatusRole> { [todo.Id] = StatusRole.Waiting, [doing.Id] = StatusRole.InWork },
            T1);

        changed.ShouldBeTrue();
        todo.Role.ShouldBe(StatusRole.Waiting);
        todo.RoleSource.ShouldBe(RoleSource.Confirmed);
        doing.RoleSource.ShouldBe(RoleSource.Confirmed);
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((2, 0, 2));
        project.UpdatedAt.ShouldBe(T1);
    }

    [Fact]
    public void ApplyStatusRoles_SameRoles_ChangesNoVersionButConfirmsSource()
    {
        var project = WithStatuses(out _, out var doing);

        var changed = project.ApplyStatusRoles(new Dictionary<Guid, StatusRole> { [doing.Id] = StatusRole.InWork }, T1);

        changed.ShouldBeFalse();
        doing.RoleSource.ShouldBe(RoleSource.Confirmed);
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((1, 0, 1));
        project.UpdatedAt.ShouldBe(T0);
    }

    [Fact]
    public void ApplyStatusRoles_UnknownStatusId_ThrowsAndChangesNothing()
    {
        var project = WithStatuses(out var todo, out _);

        Should.Throw<DomainException>(() => project.ApplyStatusRoles(
            new Dictionary<Guid, StatusRole> { [todo.Id] = StatusRole.Waiting, [Ids.New()] = StatusRole.InWork },
            T1));

        todo.Role.ShouldBe(StatusRole.NotCounted);
        todo.RoleSource.ShouldBe(RoleSource.Auto);
        project.MappingVersion.ShouldBe(1);
    }

    [Fact]
    public void ChangeComplexityMapping_Changed_BumpsComplexityAndIndexVersions()
    {
        var project = NewProject();
        var mapping = ComplexityMapping.Create(ComplexitySource.Manual, T0, [new ComplexityRule(1, 3, 4)]);

        var changed = project.ChangeComplexityMapping(mapping, T1);

        changed.ShouldBeTrue();
        project.ComplexityMapping.ShouldBe(mapping);
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((1, 1, 2));
        project.UpdatedAt.ShouldBe(T1);
    }

    [Fact]
    public void ChangeComplexityMapping_SameValue_ChangesNothing()
    {
        var project = NewProject();

        var changed = project.ChangeComplexityMapping(ComplexityMapping.Empty, T1);

        changed.ShouldBeFalse();
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((1, 0, 1));
        project.UpdatedAt.ShouldBe(T0);
    }

    [Fact]
    public void ChangeForecastParameters_Changed_BumpsIndexVersionOnly()
    {
        var project = NewProject();

        var changed = project.ChangeForecastParameters(ChangedParameters(), T1);

        changed.ShouldBeTrue();
        project.ForecastParameters.K.ShouldBe(12);
        (project.MappingVersion, project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((1, 0, 2));
        project.UpdatedAt.ShouldBe(T1);
    }

    [Fact]
    public void ChangeForecastParameters_SameValue_ChangesNothing()
    {
        var project = NewProject();

        var changed = project.ChangeForecastParameters(ForecastParameters.Default with { }, T1);

        changed.ShouldBeFalse();
        project.IndexVersion.ShouldBe(1);
        project.UpdatedAt.ShouldBe(T0);
    }

    [Fact]
    public void ChangeForecastParameters_Invalid_Throws()
    {
        var project = NewProject();

        Should.Throw<DomainException>(() => project.ChangeForecastParameters(ForecastParameters.Default with { K = 2 }, T1));

        project.ForecastParameters.ShouldBe(ForecastParameters.Default);
    }

    [Fact]
    public void UpsertStatus_New_UsesSuggestedRoleWithAutoSourceAndKeepsVersions()
    {
        var project = NewProject();

        var status = project.UpsertStatus("5", "Review", TrackerCategory.InProgress, 3, true, StatusRole.Waiting, T1);

        project.Statuses.ShouldHaveSingleItem().ShouldBeSameAs(status);
        status.Role.ShouldBe(StatusRole.Waiting);
        status.RoleSource.ShouldBe(RoleSource.Auto);
        status.FirstSeenAt.ShouldBe(T1);
        status.ProjectId.ShouldBe(project.Id);
        (project.MappingVersion, project.IndexVersion).ShouldBe((1, 1));
    }

    [Fact]
    public void UpsertStatus_Existing_UpdatesDescriptiveFieldsButNotTheRole()
    {
        var project = WithStatuses(out _, out var doing);
        project.ApplyStatusRoles(new Dictionary<Guid, StatusRole> { [doing.Id] = StatusRole.Waiting }, T1);

        var again = project.UpsertStatus("2", "Doing", TrackerCategory.Done, 9, false, StatusRole.InWork, T1.AddHours(1));

        again.ShouldBeSameAs(doing);
        project.Statuses.Count.ShouldBe(2);
        doing.Name.ShouldBe("Doing");
        doing.TrackerCategory.ShouldBe(TrackerCategory.Done);
        doing.Position.ShouldBe(9);
        doing.InWorkflow.ShouldBeFalse();
        doing.Role.ShouldBe(StatusRole.Waiting);
        doing.RoleSource.ShouldBe(RoleSource.Confirmed);
        doing.FirstSeenAt.ShouldBe(T0);
    }

    [Fact]
    public void BumpIndexVersion_IncrementsAndTouchesUpdatedAt()
    {
        var project = NewProject();

        project.BumpIndexVersion(T1);

        project.IndexVersion.ShouldBe(2);
        project.UpdatedAt.ShouldBe(T1);
        project.MappingVersion.ShouldBe(1);
    }

    [Fact]
    public void SetTrackerSettings_StoresACopy()
    {
        var project = NewProject();
        var settings = new Dictionary<string, string> { ["sprintFieldId"] = "customfield_10020" };

        project.SetTrackerSettings(settings);
        settings["sprintFieldId"] = "changed";

        project.TrackerSettings["sprintFieldId"].ShouldBe("customfield_10020");
    }

    [Fact]
    public void AddMember_Twice_Throws()
    {
        var project = NewProject();
        var developer = Ids.New();
        project.AddMember(developer, ProjectRole.Developer, Author, T1);

        Should.Throw<DomainException>(() => project.AddMember(developer, ProjectRole.TeamLead, Author, T1));
        Should.Throw<DomainException>(() => project.AddMember(Author, ProjectRole.Developer, Author, T1));
    }

    [Fact]
    public void AddMember_RecordsRoleAndWhoAddedThem()
    {
        var project = NewProject();
        var developer = Ids.New();

        project.AddMember(developer, ProjectRole.Developer, Author, T1);

        var member = project.Members.Single(m => m.UserId == developer);
        member.Role.ShouldBe(ProjectRole.Developer);
        member.AddedByUserId.ShouldBe(Author);
        member.AddedAt.ShouldBe(T1);
    }

    [Fact]
    public void RemoveMember_LastTeamLead_Throws()
    {
        var project = NewProject();
        project.AddMember(Ids.New(), ProjectRole.Developer, Author, T1);

        Should.Throw<DomainException>(() => project.RemoveMember(Author));

        project.Members.Count.ShouldBe(2);
    }

    [Fact]
    public void RemoveMember_TeamLeadWhenAnotherExists_Removes()
    {
        var project = NewProject();
        var second = Ids.New();
        project.AddMember(second, ProjectRole.TeamLead, Author, T1);

        project.RemoveMember(Author);

        project.Members.ShouldHaveSingleItem().UserId.ShouldBe(second);
    }

    [Fact]
    public void RemoveMember_Developer_Removes()
    {
        var project = NewProject();
        var developer = Ids.New();
        project.AddMember(developer, ProjectRole.Developer, Author, T1);

        project.RemoveMember(developer);

        project.Members.ShouldHaveSingleItem().UserId.ShouldBe(Author);
    }

    [Fact]
    public void RemoveMember_Unknown_Throws()
        => Should.Throw<DomainException>(() => NewProject().RemoveMember(Ids.New()));

    [Fact]
    public void ChangeMemberRole_DemotingLastTeamLead_Throws()
    {
        var project = NewProject();

        Should.Throw<DomainException>(() => project.ChangeMemberRole(Author, ProjectRole.Developer));

        project.Members.Single().Role.ShouldBe(ProjectRole.TeamLead);
    }

    [Fact]
    public void ChangeMemberRole_PromotingThenDemoting_Works()
    {
        var project = NewProject();
        var other = Ids.New();
        project.AddMember(other, ProjectRole.Developer, Author, T1);

        project.ChangeMemberRole(other, ProjectRole.TeamLead).ShouldBeTrue();
        project.ChangeMemberRole(Author, ProjectRole.Developer).ShouldBeTrue();

        project.Members.Single(m => m.UserId == Author).Role.ShouldBe(ProjectRole.Developer);
        project.Members.Single(m => m.UserId == other).Role.ShouldBe(ProjectRole.TeamLead);
    }

    [Fact]
    public void ChangeMemberRole_SameRole_ReturnsFalse()
    {
        var project = NewProject();

        project.ChangeMemberRole(Author, ProjectRole.TeamLead).ShouldBeFalse();
    }
}
