using Planner.Domain.Common;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Builders.IssueBuilder;

namespace Planner.Domain.UnitTests.Issues;

public class IssueTests
{
    private static void ShouldHoldTheInvariants(Issue issue)
    {
        if (issue.IsEligible)
        {
            issue.IsDone.ShouldBeTrue();
            issue.CompletedAt.ShouldNotBeNull();
            issue.TargetMinutes.ShouldNotBeNull();
        }
        else
        {
            issue.IneligibleReason.ShouldNotBeNull();
        }

        (issue.TargetMinutes is null).ShouldBe(issue.TargetSource is null);
        (issue.TargetMinutes ?? 1).ShouldBeGreaterThan(0);
        (issue.CompletedAt is null || issue.IsDone).ShouldBeTrue();
    }

    [Fact]
    public void Create_ACompletedIssueWithAWorklog_TargetsTheWorklog()
    {
        var issue = NewIssue();

        issue.Id.ShouldNotBe(Guid.Empty);
        issue.IsEligible.ShouldBeTrue();
        issue.TargetMinutes.ShouldBe(90);
        issue.TargetSource.ShouldBe(TargetSource.Worklog);
        issue.CompletedAt.ShouldBe(Completed);
        issue.LastSyncedAt.ShouldBe(Now);
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Create_WithoutAWorklog_TargetsTheEstimate()
    {
        var issue = NewIssue(State(timeSpentMinutes: null));

        issue.TargetMinutes.ShouldBe(120);
        issue.TargetSource.ShouldBe(TargetSource.Estimate);
        issue.IsEligible.ShouldBeTrue();
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Create_WithNeither_HasNoTarget()
    {
        var issue = NewIssue(State(timeSpentMinutes: null, estimateMinutes: null));

        issue.TargetMinutes.ShouldBeNull();
        issue.TargetSource.ShouldBeNull();
        issue.IsEligible.ShouldBeFalse();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NoTarget);
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Create_NotDone_IsNotCompleted_AndKeepsNoDate()
    {
        var issue = NewIssue(State(isDone: false));

        issue.IsDone.ShouldBeFalse();
        issue.CompletedAt.ShouldBeNull();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void Create_DoneWithoutADate_IsNoCompletedAt()
    {
        var issue = NewIssue(State() with { CompletedAt = null, CompletionBeforeCreated = true });

        issue.IsDone.ShouldBeTrue();
        issue.CompletedAt.ShouldBeNull();
        issue.CompletionBeforeCreated.ShouldBeTrue();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NoCompletedAt);
    }

    [Fact]
    public void Create_ADateOnAnIssueThatIsNotDone_Throws()
        => Should.Throw<DomainException>(() => NewIssue(State(isDone: false, completedAt: Completed)));

    [Fact]
    public void Create_ACompletionEarlierThanTheCreation_Throws()
        => Should.Throw<DomainException>(() => NewIssue(State(completedAt: Created.AddDays(-1))));

    [Fact]
    public void Create_SmallWorklog_IsBelowTheThresholdEvenWithABigEstimate()
    {
        var issue = NewIssue(State(timeSpentMinutes: 5, estimateMinutes: 480));

        issue.TargetSource.ShouldBe(TargetSource.Worklog);
        issue.IneligibleReason.ShouldBe(IneligibleReason.BelowMinThreshold);
    }

    [Fact]
    public void UpdateCurrentState_AWorklogAppears_TheTargetMovesFromTheEstimateToIt()
    {
        var issue = NewIssue(State(timeSpentMinutes: null));
        issue.TargetSource.ShouldBe(TargetSource.Estimate);

        issue.UpdateCurrentState(State(timeSpentMinutes: 200), EligibilitySettings.Default, Now.AddDays(1));

        issue.TargetMinutes.ShouldBe(200);
        issue.TargetSource.ShouldBe(TargetSource.Worklog);
        ShouldHoldTheInvariants(issue);
    }

    [Fact]
    public void UpdateCurrentState_Reopened_LosesTheCompletion()
    {
        var issue = NewIssue();

        issue.UpdateCurrentState(State(isDone: false), EligibilitySettings.Default, Now.AddDays(1));

        issue.IsEligible.ShouldBeFalse();
        issue.CompletedAt.ShouldBeNull();
        issue.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
    }

    [Fact]
    public void UpdateCurrentState_RevivesAnIssueDeletedInTheTracker()
    {
        var issue = NewIssue();
        issue.MarkDeletedInTracker(Now.AddHours(1));
        issue.DeletedInTracker.ShouldBeTrue();

        issue.UpdateCurrentState(State(), EligibilitySettings.Default, Now.AddHours(2));

        issue.DeletedInTracker.ShouldBeFalse();
    }

    [Fact]
    public void UpdateCurrentState_OtherExternalId_Throws()
    {
        var issue = NewIssue();

        Should.Throw<DomainException>(() => issue.UpdateCurrentState(State(externalId: "999"), EligibilitySettings.Default, Now));
    }

    [Fact]
    public void Create_NegativeMinutes_Throws()
    {
        Should.Throw<DomainException>(() => NewIssue(State(estimateMinutes: -1)));
        Should.Throw<DomainException>(() => NewIssue(State(timeSpentMinutes: -1)));
    }

    [Fact]
    public void Create_EmptyProject_Throws()
        => Should.Throw<DomainException>(() => Issue.Create(Guid.Empty, State(), EligibilitySettings.Default, Now));

    [Fact]
    public void ApplyComplexity_WithoutASnapshot_IsALeftAlone()
    {
        var issue = NewIssue();

        issue.ApplyComplexity(ComplexityMapping.Empty, 2);

        issue.Features.ShouldBeNull();
    }
}
