using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

public class ProjectTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddHours(1);

    private static readonly Guid Author = Ids.New();

    private static Project NewProject() => Project.Create(Ids.New(), "10001", "SCRUM", "Scrum project", Author, T0);

    private static ForecastParameters ChangedParameters() => ForecastParameters.Default with { NCl = 12 };

    [Fact]
    public void Create_SetsDefaultsAndVersions()
    {
        var project = NewProject();

        project.Id.ShouldNotBe(Guid.Empty);
        project.WorkDayMinutes.ShouldBe(Project.DefaultWorkDayMinutes);
        project.ForecastParameters.ShouldBe(ForecastParameters.Default);
        project.EligibilitySettings.ShouldBe(EligibilitySettings.Default);
        project.ComplexityMapping.ShouldBe(ComplexityMapping.Empty);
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
    public void ChangeComplexityMapping_Changed_BumpsComplexityAndIndexVersions()
    {
        var project = NewProject();
        var mapping = ComplexityMapping.Create(ComplexitySource.Manual, T0, [new ComplexityRule(1, 3, 4)]);

        var changed = project.ChangeComplexityMapping(mapping, T1);

        changed.ShouldBeTrue();
        project.ComplexityMapping.ShouldBe(mapping);
        (project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((1, 2));
        project.UpdatedAt.ShouldBe(T1);
    }

    [Fact]
    public void ChangeComplexityMapping_SameValue_ChangesNothing()
    {
        var project = NewProject();

        var changed = project.ChangeComplexityMapping(ComplexityMapping.Empty, T1);

        changed.ShouldBeFalse();
        (project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((0, 1));
        project.UpdatedAt.ShouldBe(T0);
    }

    [Fact]
    public void ChangeForecastParameters_Changed_BumpsIndexVersionOnly()
    {
        var project = NewProject();

        var changed = project.ChangeForecastParameters(ChangedParameters(), T1);

        changed.ShouldBeTrue();
        project.ForecastParameters.NCl.ShouldBe(12);
        (project.ComplexityMappingVersion, project.IndexVersion).ShouldBe((0, 2));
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

        Should.Throw<DomainException>(() => project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 3 }, T1));

        project.ForecastParameters.ShouldBe(ForecastParameters.Default);
    }

    [Fact]
    public void BumpIndexVersion_IncrementsAndTouchesUpdatedAt()
    {
        var project = NewProject();

        project.BumpIndexVersion(T1);

        project.IndexVersion.ShouldBe(2);
        project.UpdatedAt.ShouldBe(T1);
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
