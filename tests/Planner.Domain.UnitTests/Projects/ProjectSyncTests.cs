using Planner.Domain.Common;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

/// <summary>What the import asks of a project: statuses met in a history, the sync times.</summary>
public class ProjectSyncTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddHours(1);

    private static Project NewProject() => Project.Create(Ids.New(), "10001", "DEMO", "Demo Shop", Ids.New(), T0);

    // ---- RegisterStatusFromHistory --------------------------------------------------------------------------------------

    [Fact]
    public void RegisterStatusFromHistory_AddsAnUnknownStatusOutsideTheWorkflow()
    {
        var project = NewProject();

        var changed = project.RegisterStatusFromHistory("7", "In Testing", null, StatusRole.NotCounted, T1);

        changed.ShouldBeTrue();
        var status = project.Statuses.ShouldHaveSingleItem();
        status.ExternalStatusId.ShouldBe("7");
        status.Name.ShouldBe("In Testing");
        status.TrackerCategory.ShouldBe(TrackerCategory.Unknown);
        status.Role.ShouldBe(StatusRole.NotCounted);
        status.RoleSource.ShouldBe(RoleSource.Auto);
        status.InWorkflow.ShouldBeFalse();
        status.Position.ShouldBeNull();
        status.FirstSeenAt.ShouldBe(T1);
    }

    [Fact]
    public void RegisterStatusFromHistory_UsesTheCategoryItIsGiven()
    {
        var project = NewProject();

        project.RegisterStatusFromHistory("9", "Reviewing", TrackerCategory.InProgress, StatusRole.Waiting, T1);

        var status = project.Statuses.ShouldHaveSingleItem();
        status.TrackerCategory.ShouldBe(TrackerCategory.InProgress);
        status.Role.ShouldBe(StatusRole.Waiting);
    }

    [Fact]
    public void RegisterStatusFromHistory_TeachesTheCategoryToAStatusThatHadNone_ButNeverChangesTheRole()
    {
        var project = NewProject();
        project.RegisterStatusFromHistory("7", "In Testing", null, StatusRole.NotCounted, T0);

        var changed = project.RegisterStatusFromHistory("7", "In Testing", TrackerCategory.InProgress, StatusRole.InWork, T1);

        changed.ShouldBeTrue();
        var status = project.Statuses.ShouldHaveSingleItem();
        status.TrackerCategory.ShouldBe(TrackerCategory.InProgress);
        status.Role.ShouldBe(StatusRole.NotCounted);
        status.RoleSource.ShouldBe(RoleSource.Auto);
    }

    [Fact]
    public void RegisterStatusFromHistory_ChangesNothingForAKnownStatus()
    {
        var project = NewProject();
        project.UpsertStatus("2", "In Progress", TrackerCategory.InProgress, 2, true, StatusRole.InWork, T0);

        // Same id: neither a different category nor a different name nor another suggested role is taken over.
        project.RegisterStatusFromHistory("2", "Renamed", TrackerCategory.Done, StatusRole.Waiting, T1).ShouldBeFalse();
        project.RegisterStatusFromHistory("2", "In Progress", null, StatusRole.Waiting, T1).ShouldBeFalse();

        var status = project.Statuses.ShouldHaveSingleItem();
        status.Name.ShouldBe("In Progress");
        status.TrackerCategory.ShouldBe(TrackerCategory.InProgress);
        status.Role.ShouldBe(StatusRole.InWork);
        status.InWorkflow.ShouldBeTrue();
    }

    [Fact]
    public void RegisterStatusFromHistory_IgnoresAnUnknownCategoryForAnUnknownStatus()
    {
        var project = NewProject();
        project.RegisterStatusFromHistory("7", "In Testing", null, StatusRole.NotCounted, T0);

        project.RegisterStatusFromHistory("7", "In Testing", TrackerCategory.Unknown, StatusRole.NotCounted, T1).ShouldBeFalse();
    }

    [Fact]
    public void RegisterStatusFromHistory_DoesNotTouchVersionsOrTheUpdateTime()
    {
        var project = NewProject();

        project.RegisterStatusFromHistory("7", "In Testing", null, StatusRole.NotCounted, T1);
        project.RegisterStatusFromHistory("7", "In Testing", TrackerCategory.InProgress, StatusRole.NotCounted, T1);

        project.MappingVersion.ShouldBe(1);
        project.ComplexityMappingVersion.ShouldBe(0);
        project.IndexVersion.ShouldBe(1);
        project.UpdatedAt.ShouldBe(T0);
    }

    [Fact]
    public void RegisterStatusFromHistory_RejectsEmptyIdOrName()
    {
        var project = NewProject();

        Should.Throw<DomainException>(() => project.RegisterStatusFromHistory(" ", "x", null, StatusRole.NotCounted, T1));
        Should.Throw<DomainException>(() => project.RegisterStatusFromHistory("7", " ", null, StatusRole.NotCounted, T1));
    }

    // ---- sync times -----------------------------------------------------------------------------------------------------

    [Fact]
    public void CompleteFullSync_RemembersWhenAndHowFarEverythingIsKnown()
    {
        var project = NewProject();

        project.CompleteFullSync(T1, T0.AddDays(-1));

        project.LastFullSyncAt.ShouldBe(T1);
        project.SyncWatermark.ShouldBe(T0.AddDays(-1));
    }

    [Fact]
    public void CompleteFullSync_WithoutAWatermark_KeepsTheOldOne()
    {
        var project = NewProject();
        project.CompleteFullSync(T0, T0.AddDays(-2));

        project.CompleteFullSync(T1, null);

        project.LastFullSyncAt.ShouldBe(T1);
        project.SyncWatermark.ShouldBe(T0.AddDays(-2));
    }

    [Fact]
    public void AdvanceSyncWatermark_MovesForwardOnly()
    {
        var project = NewProject();

        project.AdvanceSyncWatermark(T0, T1);
        project.AdvanceSyncWatermark(T0.AddHours(-3), T1);
        project.SyncWatermark.ShouldBe(T0);

        project.AdvanceSyncWatermark(T0.AddHours(2), T1);
        project.SyncWatermark.ShouldBe(T0.AddHours(2));

        project.AdvanceSyncWatermark(null, T1);
        project.SyncWatermark.ShouldBe(T0.AddHours(2));
    }
}
