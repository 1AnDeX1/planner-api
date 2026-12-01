using Planner.Application.Abstractions.Persistence;
using Planner.Application.Features.Forecasts;

namespace Planner.Application.UnitTests.Features;

/// <summary>
/// Plan 13 (ADR 0014): the one place that says where the "actual time" of a forecast stands. The fact is the logged time of the linked issue
/// and only of a usable one; an estimate is never a fact, and the reader is told why there is none.
/// </summary>
[Trait("UC", "UC-04")]
public class ActualAvailabilityTests
{
    private static IssueActualState Issue(bool isDone = true, bool isEligible = true, bool deleted = false, int? timeSpent = 120)
        => new(isDone, isEligible, deleted, timeSpent);

    [Fact]
    public void NotLinked_IsNotLinked_WhateverElseIsGiven()
        => ActualAvailability.Evaluate(linked: false, hasActual: true, Issue()).ShouldBe((ActualStatus.NotLinked, null));

    [Fact]
    public void AFactThatIsThere_IsAvailable()
        => ActualAvailability.Evaluate(linked: true, hasActual: true, Issue()).ShouldBe((ActualStatus.Available, null));

    [Fact]
    public void LinkedByKeyOnly_TheIssueIsNotImported_IsPending()
        => ActualAvailability.Evaluate(linked: true, hasActual: false, issue: null).ShouldBe((ActualStatus.Pending, null));

    [Fact]
    public void AnIssueNotCompletedYet_IsPending()
        => ActualAvailability.Evaluate(linked: true, hasActual: false, Issue(isDone: false, isEligible: false, timeSpent: null)).ShouldBe((ActualStatus.Pending, null));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void ACompletedIssueWithoutALoggedTime_IsUnavailable_NoWorklog(int? timeSpent)
        => ActualAvailability.Evaluate(linked: true, hasActual: false, Issue(timeSpent: timeSpent)).ShouldBe((ActualStatus.Unavailable, ActualUnavailableReason.NoWorklog));

    [Fact]
    public void ACompletedIssueWithALoggedTimeThatIsUsable_IsPending_TheNextImportFillsIt()
        => ActualAvailability.Evaluate(linked: true, hasActual: false, Issue()).ShouldBe((ActualStatus.Pending, null));

    [Fact]
    public void ACompletedIssueWithALoggedTimeThatIsNotUsable_IsUnavailable_NotUsable()
        => ActualAvailability.Evaluate(linked: true, hasActual: false, Issue(isEligible: false)).ShouldBe((ActualStatus.Unavailable, ActualUnavailableReason.NotUsable));

    [Fact]
    public void AnIssueDeletedInTheTracker_IsUnavailable_NotUsable()
        => ActualAvailability.Evaluate(linked: true, hasActual: false, Issue(deleted: true)).ShouldBe((ActualStatus.Unavailable, ActualUnavailableReason.NotUsable));
}
