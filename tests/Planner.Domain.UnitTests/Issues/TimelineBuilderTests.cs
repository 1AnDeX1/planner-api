using Planner.Domain.Issues;

namespace Planner.Domain.UnitTests.Issues;

public class TimelineBuilderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

    private static readonly Guid ToDo = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid InProgress = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Review = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid Done = Guid.Parse("00000000-0000-0000-0000-000000000004");

    private static readonly Guid Alice = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Bob = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    private static DateTimeOffset At(int hours) => T0.AddHours(hours);

    private static IReadOnlyList<IntervalDraft> Build(
        Guid? initialPerson = null,
        StatusTransition[]? transitions = null,
        AssigneeChange[]? assignees = null,
        DateTimeOffset? createdAt = null)
        => TimelineBuilder.Build(createdAt ?? T0, ToDo, initialPerson, transitions ?? [], assignees ?? []);

    [Fact]
    public void Build_NoEvents_ReturnsOneOpenIntervalFromCreation()
    {
        var result = Build(Alice);

        result.ShouldBe([new IntervalDraft(ToDo, T0, null, Alice)]);
    }

    [Fact]
    public void Build_Transitions_ProduceConsecutiveIntervals_LastIsOpen()
    {
        var result = Build(transitions: [new(At(1), InProgress), new(At(3), Review), new(At(4), Done)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(1), null),
            new IntervalDraft(InProgress, At(1), At(3), null),
            new IntervalDraft(Review, At(3), At(4), null),
            new IntervalDraft(Done, At(4), null, null),
        ]);
    }

    [Fact]
    public void Build_UnsortedTransitions_AreSortedByTime()
    {
        var result = Build(transitions: [new(At(3), Review), new(At(1), InProgress)]);

        result.Select(i => i.StatusId).ShouldBe([ToDo, InProgress, Review]);
    }

    [Fact]
    public void Build_TransitionsWithTheSameTimeAcrossInput_KeepStableOrder()
    {
        // Sorted stably: the one given later wins (see the same-time rule below).
        var result = Build(transitions: [new(At(2), Review), new(At(1), InProgress), new(At(1), Done)]);

        result.Select(i => i.StatusId).ShouldBe([ToDo, Done, Review]);
    }

    [Fact]
    public void Build_TransitionToTheSameStatus_IsIgnored()
    {
        var result = Build(transitions: [new(At(1), ToDo), new(At(2), InProgress), new(At(3), InProgress)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(2), null),
            new IntervalDraft(InProgress, At(2), null, null),
        ]);
    }

    [Fact]
    public void Build_TransitionBeforeCreation_IsRaisedToCreation()
    {
        var result = Build(transitions: [new(At(-5), InProgress)]);

        // No zero-length ToDo interval: the issue effectively starts in progress.
        result.ShouldBe([new IntervalDraft(InProgress, At(0), null, null)]);
    }

    [Fact]
    public void Build_SeveralTransitionsBeforeCreation_LastOneWins()
    {
        var result = Build(transitions: [new(At(-9), InProgress), new(At(-2), Review)]);

        result.ShouldBe([new IntervalDraft(Review, At(0), null, null)]);
    }

    [Fact]
    public void Build_SeveralTransitionsAtTheSameTime_LastOneActs_NoZeroLengthInterval()
    {
        var result = Build(transitions: [new(At(1), InProgress), new(At(1), Review), new(At(2), Done)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(1), null),
            new IntervalDraft(Review, At(1), At(2), null),
            new IntervalDraft(Done, At(2), null, null),
        ]);
    }

    [Fact]
    public void Build_SameTimeTransitionsReturningToTheCurrentStatus_ChangeNothing()
    {
        var result = Build(transitions: [new(At(1), InProgress), new(At(1), ToDo)]);

        result.ShouldBe([new IntervalDraft(ToDo, At(0), null, null)]);
    }

    [Fact]
    public void Build_AssigneeChange_SplitsTheIntervalOfTheSameStatus()
    {
        var result = Build(Alice, assignees: [new(At(2), Bob)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(2), Alice),
            new IntervalDraft(ToDo, At(2), null, Bob),
        ]);
    }

    [Fact]
    public void Build_AssigneeChangeToNull_MeansNoAssignee()
    {
        var result = Build(Alice, assignees: [new(At(2), null)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(2), Alice),
            new IntervalDraft(ToDo, At(2), null, null),
        ]);
    }

    [Fact]
    public void Build_RepeatedAssignee_DoesNotSplit()
    {
        var result = Build(Alice, assignees: [new(At(1), Alice), new(At(2), Bob), new(At(3), Bob)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(2), Alice),
            new IntervalDraft(ToDo, At(2), null, Bob),
        ]);
    }

    [Fact]
    public void Build_StatusAndAssigneeChangeAtTheSameTime_ProduceOneBoundary()
    {
        var result = Build(Alice, [new(At(2), InProgress)], [new(At(2), Bob)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(2), Alice),
            new IntervalDraft(InProgress, At(2), null, Bob),
        ]);
    }

    [Fact]
    public void Build_InterleavedStatusAndAssigneeChanges_AreMerged()
    {
        var result = Build(
            Alice,
            [new(At(1), InProgress), new(At(4), Review)],
            [new(At(2), Bob), new(At(3), Alice)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(1), Alice),
            new IntervalDraft(InProgress, At(1), At(2), Alice),
            new IntervalDraft(InProgress, At(2), At(3), Bob),
            new IntervalDraft(InProgress, At(3), At(4), Alice),
            new IntervalDraft(Review, At(4), null, Alice),
        ]);
    }

    [Fact]
    public void Build_UnsortedAssigneeChanges_AreSortedByTime()
    {
        var result = Build(Alice, assignees: [new(At(3), Alice), new(At(1), Bob)]);

        result.Select(i => i.PersonId).ShouldBe([Alice, Bob, Alice]);
    }

    [Fact]
    public void Build_AssigneeChangeBeforeCreation_IsRaisedToCreation()
    {
        var result = Build(Alice, assignees: [new(At(-3), Bob)]);

        result.ShouldBe([new IntervalDraft(ToDo, At(0), null, Bob)]);
    }

    [Fact]
    public void Build_SeveralAssigneeChangesAtTheSameTime_LastOneActs()
    {
        var result = Build(assignees: [new(At(1), Alice), new(At(1), Bob)]);

        result.ShouldBe(
        [
            new IntervalDraft(ToDo, At(0), At(1), null),
            new IntervalDraft(ToDo, At(1), null, Bob),
        ]);
    }

    [Fact]
    public void Build_Result_HasNoGapsOrOverlapsAndOnlyTheLastIntervalIsOpen()
    {
        var result = Build(
            Alice,
            [new(At(5), InProgress), new(At(1), Review), new(At(1), InProgress), new(At(9), Done)],
            [new(At(2), Bob), new(At(7), null), new(At(-1), Bob)]);

        for (var i = 0; i < result.Count - 1; i++)
        {
            result[i].EndAt.ShouldBe(result[i + 1].StartAt);
            result[i].EndAt!.Value.ShouldBeGreaterThan(result[i].StartAt);
        }

        result[^1].EndAt.ShouldBeNull();
        result[0].StartAt.ShouldBe(T0);
    }

    [Fact]
    public void Build_DoesNotModifyItsInput()
    {
        StatusTransition[] transitions = [new(At(3), Review), new(At(1), InProgress)];

        Build(transitions: transitions);

        transitions.Select(t => t.ToStatusId).ShouldBe([Review, InProgress]);
    }
}
