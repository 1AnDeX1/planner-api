using Planner.Domain.Issues;
using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Issues;

public class PrimaryPersonSelectorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

    private static readonly Guid ToDo = Guid.NewGuid();
    private static readonly Guid InProgress = Guid.NewGuid();
    private static readonly Guid Blocked = Guid.NewGuid();

    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();
    private static readonly Guid Robot = Guid.NewGuid();

    private static readonly IReadOnlyDictionary<Guid, StatusInfo> Statuses = new Dictionary<Guid, StatusInfo>
    {
        [ToDo] = new(ToDo, StatusRole.NotCounted, TrackerCategory.ToDo),
        [InProgress] = new(InProgress, StatusRole.InWork, TrackerCategory.InProgress),
        [Blocked] = new(Blocked, StatusRole.Waiting, TrackerCategory.InProgress),
    };

    private static IntervalDraft Interval(Guid status, int startHour, int endHour, Guid? person)
        => new(status, T0.AddHours(startHour), T0.AddHours(endHour), person);

    private static Guid? Select(IntervalDraft[] intervals, int[] minutes, params Guid[] bots)
        => PrimaryPersonSelector.Select(
            intervals,
            new ActiveTimeResult(minutes.Sum(), 1, false, minutes),
            Statuses,
            bots.ToHashSet());

    [Fact]
    public void Select_PersonWithMostInWorkMinutes_Wins()
    {
        IntervalDraft[] intervals =
        [
            Interval(InProgress, 0, 1, Alice),
            Interval(InProgress, 1, 5, Bob),
            Interval(InProgress, 5, 6, Alice),
        ];

        Select(intervals, [60, 240, 60]).ShouldBe(Bob);
    }

    [Fact]
    public void Select_SumsAllIntervalsOfTheSamePerson()
    {
        IntervalDraft[] intervals =
        [
            Interval(InProgress, 0, 1, Alice),
            Interval(InProgress, 1, 3, Bob),
            Interval(InProgress, 3, 5, Alice),
        ];

        Select(intervals, [100, 150, 100]).ShouldBe(Alice);
    }

    [Fact]
    public void Select_OnlyInWorkIntervalsCount()
    {
        IntervalDraft[] intervals =
        [
            Interval(ToDo, 0, 3, Bob),
            Interval(Blocked, 3, 6, Bob),
            Interval(InProgress, 6, 7, Alice),
        ];

        Select(intervals, [0, 0, 60]).ShouldBe(Alice);
    }

    [Fact]
    public void Select_BotsAreExcluded()
    {
        IntervalDraft[] intervals =
        [
            Interval(InProgress, 0, 5, Robot),
            Interval(InProgress, 5, 6, Alice),
        ];

        Select(intervals, [300, 60], Robot).ShouldBe(Alice);
    }

    [Fact]
    public void Select_UnassignedIntervalsAreExcluded()
    {
        IntervalDraft[] intervals =
        [
            Interval(InProgress, 0, 5, null),
            Interval(InProgress, 5, 6, Alice),
        ];

        Select(intervals, [300, 60]).ShouldBe(Alice);
    }

    [Fact]
    public void Select_Tie_GoesToThePersonWhoStartedFirst()
    {
        IntervalDraft[] intervals =
        [
            Interval(InProgress, 0, 1, Alice),
            Interval(InProgress, 1, 2, Bob),
            Interval(InProgress, 2, 3, Alice),
            Interval(InProgress, 3, 4, Bob),
        ];

        Select(intervals, [60, 60, 60, 60]).ShouldBe(Alice);
    }

    [Fact]
    public void Select_TieIsResolvedByTheEarliestInWorkInterval_NotByTheOrderInTheInput()
    {
        IntervalDraft[] intervals =
        [
            Interval(Blocked, 0, 4, Bob),
            Interval(InProgress, 4, 5, Alice),
            Interval(InProgress, 5, 6, Bob),
        ];

        Select(intervals, [0, 60, 60]).ShouldBe(Alice);
    }

    [Fact]
    public void Select_NoInWorkIntervalsOfAPerson_ReturnsNull()
    {
        IntervalDraft[] intervals = [Interval(ToDo, 0, 3, Alice), Interval(Blocked, 3, 6, Bob)];

        Select(intervals, [0, 0]).ShouldBeNull();
    }

    [Fact]
    public void Select_OnlyBotsAndUnassigned_ReturnsNull()
    {
        IntervalDraft[] intervals = [Interval(InProgress, 0, 3, Robot), Interval(InProgress, 3, 6, null)];

        Select(intervals, [60, 60], Robot).ShouldBeNull();
    }

    [Fact]
    public void Select_NoIntervals_ReturnsNull()
        => Select([], []).ShouldBeNull();

    [Fact]
    public void Select_InWorkIntervalsWithoutWorkingMinutes_ReturnsNull()
    {
        IntervalDraft[] intervals = [Interval(InProgress, 0, 1, Alice)];

        Select(intervals, [0]).ShouldBeNull();
    }

    [Fact]
    public void Select_MinutesNotMatchingIntervals_Throws()
    {
        IntervalDraft[] intervals = [Interval(InProgress, 0, 1, Alice)];

        Should.Throw<ArgumentException>(() => Select(intervals, [60, 60]));
    }
}
