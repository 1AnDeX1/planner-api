using Planner.Domain.Common;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.UnitTests.Builders;
using static Planner.Domain.UnitTests.Builders.IssueBuilder;

namespace Planner.Domain.UnitTests.Issues;

public class IssueTests
{
    private static readonly DateTimeOffset Later = Now.AddHours(5);

    private static void ShouldHoldTheInvariants(Issue issue)
    {
        if (issue.IsEligible)
        {
            issue.CompletedAt.ShouldNotBeNull();
            issue.ActiveMinutes.ShouldNotBeNull();
        }
        else
        {
            issue.IneligibleReason.ShouldNotBeNull();
        }

        (issue.ActiveMinutes ?? 0).ShouldBeGreaterThanOrEqualTo(0);
    }

    // ---- creation and current state -------------------------------------------------------------------------------------

    [Fact]
    public void Create_StartsAsNotCompletedAndNotEligible()
    {
        var issue = Issue.Create(ProjectId, State(snapshotQuality: SnapshotQuality.Reconstructed), Now);

        issue.Id.ShouldNotBe(Guid.Empty);
        issue.ProjectId.ShouldBe(ProjectId);
        issue.IsEligible.ShouldBeFalse();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reconstructed);
        issue.DeletedInTracker.ShouldBeFalse();
        issue.LastSyncedAt.ShouldBe(Now);
        issue.Reopened.ShouldBeFalse();
        issue.CompletedAt.ShouldBeNull();
        issue.ActiveMinutes.ShouldBeNull();
        issue.Features.ShouldBeNull();
        issue.Intervals.ShouldBeEmpty();
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Create_CopiesTheCurrentState()
    {
        var state = State();

        var issue = Issue.Create(ProjectId, state, Now);

        issue.ExternalId.ShouldBe(state.ExternalId);
        issue.ExternalKey.ShouldBe(state.Key);
        issue.IssueType.ShouldBe("Bug");
        issue.Priority.ShouldBe("High");
        issue.ParentExternalKey.ShouldBe("SCRUM-100");
        issue.Summary.ShouldBe(state.Summary);
        issue.Description.ShouldBe("Large files only");
        issue.Components.ShouldBe(["Backend", "api"]);
        issue.Labels.ShouldBe(["csv"]);
        issue.CreatedAt.ShouldBe(state.CreatedAt);
        issue.Resolution.ShouldBe("Done");
        issue.OriginalEstimateMinutes.ShouldBe(120);
        issue.StoryPoints.ShouldBe(3m);
        issue.TimeSpentMinutes.ShouldBe(90);
        issue.FinalStatusId.ShouldBe(Done);
        issue.ExternalUpdatedAt.ShouldBe(state.ExternalUpdatedAt);
        issue.Url.ShouldBe(state.Url);
    }

    [Fact]
    public void Create_KeepsInstantsInUtc()
    {
        var issue = Issue.Create(ProjectId, State(), Mon(9).ToOffset(TimeSpan.FromHours(2)));

        issue.LastSyncedAt.Offset.ShouldBe(TimeSpan.Zero);
        issue.CreatedAt.Offset.ShouldBe(TimeSpan.Zero);
        issue.ExternalUpdatedAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Theory]
    [InlineData("externalId")]
    [InlineData("key")]
    [InlineData("issueType")]
    [InlineData("summary")]
    [InlineData("url")]
    public void Create_RequiredTextMissing_Throws(string field)
    {
        var state = field switch
        {
            "externalId" => State(externalId: " "),
            "key" => State(key: ""),
            "issueType" => State(issueType: ""),
            "summary" => State(summary: " "),
            _ => State() with { Url = "" },
        };

        Should.Throw<DomainException>(() => Issue.Create(ProjectId, state, Now));
    }

    [Fact]
    public void Create_EmptyProject_Throws()
        => Should.Throw<DomainException>(() => Issue.Create(Guid.Empty, State(), Now));

    [Fact]
    public void Create_NegativeMinutes_Throws()
    {
        Should.Throw<DomainException>(() => Issue.Create(ProjectId, State() with { OriginalEstimateMinutes = -1 }, Now));
        Should.Throw<DomainException>(() => Issue.Create(ProjectId, State() with { TimeSpentMinutes = -1 }, Now));
    }

    [Fact]
    public void UpdateCurrentState_ReplacesTheCurrentFields_AndRevivesAnIssueDeletedInTheTracker()
    {
        var issue = NewIssue();
        issue.MarkDeletedInTracker(Now.AddHours(1));

        var changed = State(key: "SCRUM-7", summary: "New title", resolution: "Fixed") with
        {
            Priority = null,
            Components = ["ui"],
            Labels = [],
            StoryPoints = 8m,
            ExternalUpdatedAt = Wed(18),
        };
        issue.UpdateCurrentState(changed, Later);

        issue.ExternalKey.ShouldBe("SCRUM-7");
        issue.Summary.ShouldBe("New title");
        issue.Resolution.ShouldBe("Fixed");
        issue.Priority.ShouldBeNull();
        issue.Components.ShouldBe(["ui"]);
        issue.Labels.ShouldBeEmpty();
        issue.StoryPoints.ShouldBe(8m);
        issue.ExternalUpdatedAt.ShouldBe(Wed(18));
        issue.DeletedInTracker.ShouldBeFalse();
        issue.LastSyncedAt.ShouldBe(Later);
    }

    [Fact]
    public void UpdateCurrentState_DoesNotTouchDerivedFields()
    {
        var issue = WithTimeline((Mon(10), InProgress), (Mon(12), Done));
        issue.Recalculate(Context(), Now);

        issue.UpdateCurrentState(State(summary: "Another"), Later);

        issue.IsEligible.ShouldBeTrue();
        issue.ActiveMinutes.ShouldBe(120);
        issue.Intervals.Count.ShouldBe(3);
    }

    [Fact]
    public void UpdateCurrentState_AnotherExternalId_Throws()
        => Should.Throw<DomainException>(() => NewIssue().UpdateCurrentState(State(externalId: "99999"), Later));

    [Fact]
    public void UpdateCurrentState_InvalidState_Throws()
        => Should.Throw<DomainException>(() => NewIssue().UpdateCurrentState(State(summary: ""), Later));

    [Fact]
    public void MarkDeletedInTracker_FlagsTheIssue_AndKeepsTheData()
    {
        var issue = WithTimeline((Mon(10), InProgress), (Mon(12), Done));
        issue.Recalculate(Context(), Now);

        issue.MarkDeletedInTracker(Later);

        issue.DeletedInTracker.ShouldBeTrue();
        issue.LastSyncedAt.ShouldBe(Later);
        issue.Intervals.Count.ShouldBe(3);
        issue.ActiveMinutes.ShouldBe(120);
        issue.Summary.ShouldBe("Export report to CSV fails");
    }

    // ---- timeline -------------------------------------------------------------------------------------------------------

    [Fact]
    public void ReplaceTimeline_AssignsSequentialNumbers_AndKeepsTheDrafts()
    {
        var issue = NewIssue();
        var drafts = TimelineBuilder.Build(
            Mon(9),
            ToDo,
            Alice,
            [new(Mon(10), InProgress), new(Mon(12), Done)],
            [new(Mon(11), Bob)]);

        issue.ReplaceTimeline(drafts);

        issue.Intervals.Select(i => i.Seq).ShouldBe([0, 1, 2, 3]);
        issue.Intervals.Select(i => i.ProjectStatusId).ShouldBe([ToDo, InProgress, InProgress, Done]);
        issue.Intervals.Select(i => i.PersonId).ShouldBe([Alice, Alice, Bob, Bob]);
        issue.Intervals.Select(i => i.StartAt).ShouldBe([Mon(9), Mon(10), Mon(11), Mon(12)]);
        issue.Intervals.Select(i => i.EndAt).ShouldBe([Mon(10), Mon(11), Mon(12), null]);
        issue.Intervals.ShouldAllBe(i => i.IssueId == issue.Id && i.Id != Guid.Empty);
    }

    [Fact]
    public void ReplaceTimeline_ReplacesThePreviousTimelineEntirely()
    {
        var issue = WithTimeline((Mon(10), InProgress), (Mon(12), Done));
        var firstIds = issue.Intervals.Select(i => i.Id).ToArray();

        WithTimeline(issue, null, (Mon(11), InProgress));

        issue.Intervals.Select(i => i.Seq).ShouldBe([0, 1]);
        issue.Intervals.Select(i => i.Id).ShouldNotContain(id => firstIds.Contains(id));
    }

    [Fact]
    public void ReplaceTimeline_Empty_IsAllowedAndClearsTheTimeline()
    {
        var issue = WithTimeline((Mon(10), InProgress));

        issue.ReplaceTimeline([]);

        issue.Intervals.ShouldBeEmpty();
    }

    [Fact]
    public void ReplaceTimeline_ConvertsToUtc()
    {
        var issue = NewIssue();

        issue.ReplaceTimeline([new IntervalDraft(ToDo, Mon(9).ToOffset(TimeSpan.FromHours(2)), null, null)]);

        issue.Intervals[0].StartAt.Offset.ShouldBe(TimeSpan.Zero);
        issue.Intervals[0].StartAt.ShouldBe(Mon(9));
    }

    [Fact]
    public void ReplaceTimeline_Gap_Throws()
    {
        var issue = NewIssue();

        Should.Throw<DomainException>(() => issue.ReplaceTimeline(
        [
            new IntervalDraft(ToDo, Mon(9), Mon(10), null),
            new IntervalDraft(InProgress, Mon(11), null, null),
        ]));
    }

    [Fact]
    public void ReplaceTimeline_Overlap_Throws()
    {
        var issue = NewIssue();

        Should.Throw<DomainException>(() => issue.ReplaceTimeline(
        [
            new IntervalDraft(ToDo, Mon(9), Mon(11), null),
            new IntervalDraft(InProgress, Mon(10), null, null),
        ]));
    }

    [Fact]
    public void ReplaceTimeline_OpenIntervalThatIsNotTheLast_Throws()
    {
        var issue = NewIssue();

        Should.Throw<DomainException>(() => issue.ReplaceTimeline(
        [
            new IntervalDraft(ToDo, Mon(9), null, null),
            new IntervalDraft(InProgress, Mon(10), null, null),
        ]));
    }

    [Fact]
    public void ReplaceTimeline_Unsorted_Throws()
    {
        var issue = NewIssue();

        Should.Throw<DomainException>(() => issue.ReplaceTimeline(
        [
            new IntervalDraft(InProgress, Mon(10), Mon(11), null),
            new IntervalDraft(ToDo, Mon(9), Mon(10), null),
        ]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ReplaceTimeline_IntervalThatEndsNotAfterItsStart_Throws(int endOffsetHours)
    {
        var issue = NewIssue();

        Should.Throw<DomainException>(() => issue.ReplaceTimeline([new IntervalDraft(ToDo, Mon(9), Mon(9).AddHours(endOffsetHours), null)]));
    }

    [Fact]
    public void ReplaceTimeline_EmptyStatusId_Throws()
        => Should.Throw<DomainException>(() => NewIssue().ReplaceTimeline([new IntervalDraft(Guid.Empty, Mon(9), null, null)]));

    [Fact]
    public void ReplaceTimeline_Invalid_LeavesThePreviousTimelineIntact()
    {
        var issue = WithTimeline((Mon(10), InProgress));

        Should.Throw<DomainException>(() => issue.ReplaceTimeline(
        [
            new IntervalDraft(ToDo, Mon(9), Mon(10), null),
            new IntervalDraft(InProgress, Mon(11), null, null),
        ]));

        issue.Intervals.Count.ShouldBe(2);
        issue.Intervals[1].ProjectStatusId.ShouldBe(InProgress);
    }

    // ---- features and complexity ----------------------------------------------------------------------------------------

    [Fact]
    public void ReplaceFeatures_SetsTheSnapshot()
    {
        var issue = NewIssue();
        var features = IssueFeaturesBuilder.Build(
            new CreationSnapshot("Bug", ["api"], [], "Export fails", ""),
            3m,
            ComplexityMapping.Empty,
            0,
            Now);

        issue.ReplaceFeatures(features);

        issue.Features.ShouldBeSameAs(features);
    }

    [Fact]
    public void ApplyComplexity_RecomputesFromTheStoredStoryPoints()
    {
        var issue = NewIssue();
        issue.ReplaceFeatures(IssueFeaturesBuilder.Build(
            new CreationSnapshot("Bug", [], [], "Export fails", ""),
            4m,
            ComplexityMapping.Empty,
            0,
            Now));
        issue.Features!.Complexity.ShouldBeNull();

        var mapping = ComplexityMapping.Create(ComplexitySource.Manual, Now, [new ComplexityRule(0, 5, 3), new ComplexityRule(6, 99999.99m, 8)]);
        issue.ApplyComplexity(mapping, 4);

        issue.Features.Complexity.ShouldBe(3);
        issue.Features.ComplexityMappingVersion.ShouldBe(4);
        issue.Features.StoryPoints.ShouldBe(4m);
    }

    [Fact]
    public void ApplyComplexity_WithoutFeatures_ChangesNothing()
    {
        var issue = NewIssue();

        issue.ApplyComplexity(ComplexityMapping.Empty, 4);

        issue.Features.ShouldBeNull();
    }

    // ---- Recalculate: the full scenarios of plan 04 ---------------------------------------------------------------------

    private static Issue Scenario()
        => WithTimeline(
            (Mon(10), InProgress),
            (Mon(16), Blocked),
            (Tue(10), InProgress),
            (Tue(12), CodeReview),
            (Tue(15), Done));

    [Fact]
    public void Recalculate_OrdinaryIssue_660Minutes_TwoEpisodes_Eligible()
    {
        var issue = Scenario();

        issue.Recalculate(Context(), Now);

        issue.ActiveMinutes.ShouldBe(660);
        issue.Episodes.ShouldBe(2);
        issue.Reopened.ShouldBeFalse();
        issue.CompletedAt.ShouldBe(Tue(15));
        issue.IsEligible.ShouldBeTrue();
        issue.IneligibleReason.ShouldBeNull();
        issue.ActiveTimeMappingVersion.ShouldBe(1);
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Recalculate_CodeReviewIsWaiting_480Minutes_TwoEpisodes()
    {
        var issue = Scenario();

        issue.Recalculate(Context(StatusRole.Waiting, mappingVersion: 2), Now);

        issue.ActiveMinutes.ShouldBe(480);
        issue.Episodes.ShouldBe(2);
        issue.CompletedAt.ShouldBe(Tue(15));
        issue.IsEligible.ShouldBeTrue();
        issue.ActiveTimeMappingVersion.ShouldBe(2);
    }

    [Fact]
    public void Recalculate_ReopenedIssue_CompletedAtIsTheFinalDone()
    {
        var issue = WithTimeline(
            (Mon(10), InProgress),
            (Mon(12), Done),
            (Tue(10), InProgress),
            (Tue(11), Done));

        issue.Recalculate(Context(), Now);

        issue.Reopened.ShouldBeTrue();
        issue.Episodes.ShouldBe(2);
        issue.ActiveMinutes.ShouldBe(120 + 60);
        issue.CompletedAt.ShouldBe(Tue(11));
        issue.IsEligible.ShouldBeTrue();
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Recalculate_IssueWithoutInWorkTime_IsNotEligible()
    {
        var issue = WithTimeline((Mon(10), Blocked), (Mon(12), Done));

        issue.Recalculate(Context(), Now);

        issue.ActiveMinutes.ShouldBe(0);
        issue.Episodes.ShouldBe(0);
        issue.CompletedAt.ShouldBe(Mon(12));
        issue.IsEligible.ShouldBeFalse();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NoInWorkTime);
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Recalculate_StillOpen_HasNoCompletionTime()
    {
        var issue = WithTimeline((Mon(10), InProgress), (Mon(12), Blocked));

        issue.Recalculate(Context(), Now);

        issue.CompletedAt.ShouldBeNull();
        issue.IsEligible.ShouldBeFalse();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
        issue.ActiveMinutes.ShouldBe(120);
    }

    [Fact]
    public void Recalculate_ReopenedAndNotFinishedAgain_HasNoCompletionTime()
    {
        var issue = WithTimeline((Mon(10), InProgress), (Mon(12), Done), (Tue(10), InProgress));

        issue.Recalculate(Context(), Now);

        issue.Reopened.ShouldBeTrue();
        issue.CompletedAt.ShouldBeNull();
        issue.IsEligible.ShouldBeFalse();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
    }

    [Fact]
    public void Recalculate_CompletionTimeIsTheStartOfTheWholeDoneTail()
    {
        var issue = WithTimeline((Mon(10), InProgress), (Mon(12), Done));
        // The same status, but another person from Mon 14:00: still one tail of Done intervals.
        issue.ReplaceTimeline(TimelineBuilder.Build(
            Mon(9),
            ToDo,
            null,
            [new(Mon(10), InProgress), new(Mon(12), Done)],
            [new(Mon(14), Bob)]));

        issue.Recalculate(Context(), Now);

        issue.Intervals.Count.ShouldBe(4);
        issue.CompletedAt.ShouldBe(Mon(12));
    }

    [Fact]
    public void Recalculate_NoTimeline_IsNotCompleted()
    {
        var issue = NewIssue();

        issue.Recalculate(Context(mappingVersion: 5), Now);

        issue.CompletedAt.ShouldBeNull();
        issue.ActiveMinutes.ShouldBe(0);
        issue.IsEligible.ShouldBeFalse();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
        issue.ActiveTimeMappingVersion.ShouldBe(5);
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Recalculate_BelowTheThreshold_IsNotEligible()
    {
        var issue = WithTimeline((Mon(10), InProgress), (Mon(10, 5), Done));

        issue.Recalculate(Context(), Now);

        issue.ActiveMinutes.ShouldBe(5);
        issue.IneligibleReason.ShouldBe(IneligibleReason.BelowMinThreshold);
    }

    [Fact]
    public void Recalculate_ExcludedResolution_IsNotEligible()
    {
        var issue = WithTimeline(NewIssue(State(resolution: "Won't Fix")), null, (Mon(10), InProgress), (Mon(12), Done));

        issue.Recalculate(Context(), Now);

        issue.ActiveMinutes.ShouldBe(120);
        issue.IneligibleReason.ShouldBe(IneligibleReason.ExcludedResolution);
    }

    [Fact]
    public void Recalculate_InconsistentSnapshot_IsNotEligible()
    {
        var issue = WithTimeline(NewIssue(State(snapshotQuality: SnapshotQuality.Inconsistent)), null, (Mon(10), InProgress), (Mon(12), Done));

        issue.Recalculate(Context(), Now);

        issue.IneligibleReason.ShouldBe(IneligibleReason.SnapshotInconsistent);
    }

    [Fact]
    public void Recalculate_PicksThePrimaryPerson_WithoutBots()
    {
        var issue = NewIssue();
        issue.ReplaceTimeline(TimelineBuilder.Build(
            Mon(9),
            ToDo,
            null,
            [new(Mon(10), InProgress), new(Mon(16), Done)],
            [new(Mon(10), Robot), new(Mon(11), Alice), new(Mon(13), Bob)]));

        issue.Recalculate(Context(bots: Robot), Now);

        // Robot 60 min, Alice 120 min, Bob 180 min.
        issue.PrimaryPersonId.ShouldBe(Bob);
    }

    [Fact]
    public void Recalculate_UnknownStatus_Throws()
    {
        var issue = WithTimeline((Mon(10), Guid.NewGuid()));

        Should.Throw<ArgumentException>(() => issue.Recalculate(Context(), Now));
    }

    [Fact]
    public void Recalculate_TwiceWithTheSameContext_GivesTheSameResult()
    {
        var issue = Scenario();

        issue.Recalculate(Context(), Now);
        var first = (issue.ActiveMinutes, issue.Episodes, issue.CompletedAt, issue.IsEligible);
        issue.Recalculate(Context(), Later);

        (issue.ActiveMinutes, issue.Episodes, issue.CompletedAt, issue.IsEligible).ShouldBe(first);
    }

    [Fact]
    public void Recalculate_AfterTheRolesChange_ReplacesThePreviousResult()
    {
        var issue = Scenario();
        issue.Recalculate(Context(), Now);

        issue.Recalculate(Context(StatusRole.Waiting, mappingVersion: 2), Later);

        issue.ActiveMinutes.ShouldBe(480);
        issue.ActiveTimeMappingVersion.ShouldBe(2);
    }

    [Fact]
    public void Recalculate_UsesTheCompletionTimeFromTheTimeline_NotFromTheResolutionDate()
    {
        var issue = Scenario();

        issue.Recalculate(Context(), Now);

        issue.CompletedAt.ShouldBe(Tue(15));
        issue.ExternalUpdatedAt.ShouldNotBe(issue.CompletedAt!.Value);
    }
}
