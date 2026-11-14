using Planner.Application.Features.Analytics;
using Planner.Infrastructure.Persistence.Seed;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.IntegrationTests.Seed;

/// <summary>Plan 12, test 2: the specification is built from the size of a group and keeps the rules C1 to C4.</summary>
public class DemoFeedbackSpecTests
{
    private static readonly DemoMonth Last = new(2026, 9);

    public static TheoryData<int> GroupSizes => new(3, 4, 5, 6);

    [Theory]
    [MemberData(nameof(GroupSizes))]
    public void Build_KeepsTheRules_ForEveryGroupSize(int group)
    {
        var plan = DemoFeedbackSpec.Build(group, Last);

        plan.GroupSize.ShouldBe(group);
        plan.AuthorCount.ShouldBe(group + 2);

        // C1: one month one author short of a group; every other has a group at least.
        var hidden = Enumerable.Range(0, plan.Months.Count).Where(month => plan.AuthorsIn(month) == group - 1).ToArray();
        hidden.ShouldBe([plan.HiddenMonth]);
        plan.ShownMonths.ShouldAllBe(month => plan.AuthorsIn(month) >= group);

        // The month with too few forecasts exists exactly when a group of authors can make fewer forecasts than a sample needs.
        var thin = plan.ShownMonths.Where(month => plan.ForecastsIn(month) < AnalyticsRules.MinSamples).ToArray();
        if (group < AnalyticsRules.MinSamples)
        {
            thin.ShouldBe([plan.LowDataMonth!.Value]);
            plan.AuthorsIn(plan.LowDataMonth.Value).ShouldBe(group);
        }
        else
        {
            thin.ShouldBeEmpty();
            plan.LowDataMonth.ShouldBeNull();
        }

        // C2: the team lead has a profile, the developer one forecast too few.
        plan.ForecastsBy(0).ShouldBeGreaterThanOrEqualTo(AnalyticsRules.MinSamples);
        plan.ForecastsBy(1).ShouldBe(AnalyticsRules.MinSamples - 1);

        // C3 and C4.
        plan.ShownMonths.Count().ShouldBeGreaterThanOrEqualTo(3);
        plan.HiddenMonth.ShouldBe(DemoFeedbackSpec.MonthCount - 2);
        if (plan.LowDataMonth is { } low)
        {
            low.ShouldBe(DemoFeedbackSpec.MonthCount - 3);
        }

        // The totals agree: by author and by month.
        Enumerable.Range(0, plan.AuthorCount).Sum(plan.ForecastsBy).ShouldBe(plan.Total);
        Enumerable.Range(0, plan.Months.Count).Sum(plan.ForecastsIn).ShouldBe(plan.Total);
    }

    [Fact]
    public void Build_ForAGroupOfThree_IsTheMatrixOfThePlan()
    {
        var plan = DemoFeedbackSpec.Build(3, Last);

        int[][] expected =
        [
            [3, 1, 2, 1, 1],
            [2, 1, 2, 2, 2],
            [3, 1, 2, 2, 2],
            [2, 0, 1, 1, 0],
            [2, 0, 1, 0, 0],
            [3, 1, 3, 3, 2],
        ];
        for (var month = 0; month < expected.Length; month++)
        {
            for (var author = 0; author < expected[month].Length; author++)
            {
                plan.Count(month, author).ShouldBe(expected[month][author], $"month {month}, author {author}");
            }
        }

        plan.Total.ShouldBe(46);
        plan.Months.Select(month => month.ToString()).ShouldBe(["2026-04", "2026-05", "2026-06", "2026-07", "2026-08", "2026-09"]);
        plan.HiddenMonth.ShouldBe(4);
        plan.LowDataMonth.ShouldBe(3);
    }

    [Fact]
    public void Build_TooLargeAGroup_IsRefusedWithAnExplanation()
    {
        var thrown = Should.Throw<InvalidOperationException>(() => DemoFeedbackSpec.Build(DemoFeedbackSpec.MaxGroupSize + 1, Last));

        thrown.Message.ShouldContain("kMinGroup");
    }

    [Fact]
    public void Build_TakesTheSizeOfAGroupFromTheArgument_NotFromANumberOfItsOwn()
    {
        var three = DemoFeedbackSpec.Build(3, Last);
        var five = DemoFeedbackSpec.Build(5, Last);

        five.AuthorCount.ShouldNotBe(three.AuthorCount);
        five.AuthorsIn(five.HiddenMonth).ShouldBe(4);
        three.AuthorsIn(three.HiddenMonth).ShouldBe(2);
    }

    [Fact]
    public void Build_TheSizeOfAGroupIsNeverBelowTheFloorOfTheAnalytics()
    {
        // GroupSize(kMinGroup) is what the seed passes in; below the floor it would not be a group at all.
        Should.Throw<InvalidOperationException>(() => DemoFeedbackSpec.Build(AnalyticsRules.MinGroupFloor - 1, Last));
        AnalyticsRules.GroupSize(1).ShouldBe(AnalyticsRules.MinGroupFloor);
    }

    [Fact]
    public void Months_AreTheLastOneAndTheFiveBeforeIt_AcrossAYear()
    {
        var plan = DemoFeedbackSpec.Build(3, new DemoMonth(2027, 2));

        plan.Months.Select(month => month.ToString()).ShouldBe(["2026-09", "2026-10", "2026-11", "2026-12", "2027-01", "2027-02"]);
        new DemoMonth(2026, 9).End.ShouldBe(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void TheInventedAuthors_HaveNoNameOrAddressOfTheDemoTrackersPeople()
    {
        var names = Roster.People.Select(person => person.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (displayName, email) in DemoFeedbackSpec.GhostAuthors)
        {
            names.ShouldNotContain(displayName);
            email.ShouldEndWith("@demo.local");
        }

        DemoFeedbackSpec.GhostAuthors.Select(author => author.Email).Distinct().Count().ShouldBe(DemoFeedbackSpec.GhostAuthors.Count);
        DemoFeedbackSpec.GhostAuthors.Count.ShouldBe(8);
    }
}
