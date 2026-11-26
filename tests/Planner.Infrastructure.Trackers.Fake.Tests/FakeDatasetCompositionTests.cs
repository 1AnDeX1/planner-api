using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>
/// The exact make-up of the two demo projects (plan 05, redrawn by plan 13): how many issues carry a worklog, how many only an
/// estimate, how many nothing, and the rough shape of their distributions.
/// </summary>
public class FakeDatasetCompositionTests
{
    private static int Count(string key, FakeIssueCategory category)
        => DatasetAccess.Truth(key).CountByCategory(category);

    private static int CountBySource(string key, TargetSource? source, bool completedOnly = true)
        => DatasetAccess.Pairs(key).Count(pair => pair.Truth.TargetSource == source && (!completedOnly || pair.Issue.IsDone));

    [Fact]
    public void Demo_Has700CompletedAnd15OpenIssues()
    {
        DatasetAccess.Completed("DEMO").Count().ShouldBe(700);
        DatasetAccess.Open("DEMO").Count().ShouldBe(15);
        DatasetAccess.Project("DEMO").Issues.Count.ShouldBe(715);
    }

    [Fact]
    public void Demo_CompletedIssues_FollowTheCategoriesOfTheTruth()
    {
        Count("DEMO", FakeIssueCategory.Eligible).ShouldBe(640);
        Count("DEMO", FakeIssueCategory.ExcludedResolution).ShouldBe(24);
        Count("DEMO", FakeIssueCategory.BelowMinThreshold).ShouldBe(20);
        Count("DEMO", FakeIssueCategory.NoTarget).ShouldBe(12);
        Count("DEMO", FakeIssueCategory.SnapshotInconsistent).ShouldBe(4);
        Count("DEMO", FakeIssueCategory.Open).ShouldBe(15);
    }

    [Fact]
    public void Demo_CompletedIssues_BySourceOfTheTarget_AreWorklog444_Estimate244_None12()
    {
        CountBySource("DEMO", TargetSource.Worklog).ShouldBe(444);
        CountBySource("DEMO", TargetSource.Estimate).ShouldBe(244);
        CountBySource("DEMO", null).ShouldBe(12);
    }

    [Fact]
    public void Demo_EligibleIssues_AreWorklog400_AndEstimate240()
    {
        var eligible = DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.Category == FakeIssueCategory.Eligible).ToArray();

        eligible.Count(pair => pair.Truth.TargetSource == TargetSource.Worklog).ShouldBe(400);
        eligible.Count(pair => pair.Truth.TargetSource == TargetSource.Estimate).ShouldBe(240);
        eligible.Count(pair => pair.Issue.TimeSpentMinutes is > 0 && pair.Issue.OriginalEstimateMinutes is > 0).ShouldBe(280);
        eligible.Count(pair => pair.Issue.TimeSpentMinutes is > 0 && pair.Issue.OriginalEstimateMinutes is null).ShouldBe(120);
    }

    [Fact]
    public void Demo_ExcludedResolutions_AreSplitTenSevenSeven()
    {
        var byResolution = DatasetAccess.Pairs("DEMO")
            .Where(pair => pair.Truth.Category == FakeIssueCategory.ExcludedResolution)
            .GroupBy(pair => pair.Issue.Resolution)
            .ToDictionary(group => group.Key!, group => group.Count());

        byResolution.ShouldBe(new Dictionary<string, int> { ["Won't Fix"] = 10, ["Duplicate"] = 7, ["Cannot Reproduce"] = 7 }, ignoreOrder: true);
    }

    [Fact]
    public void Demo_BelowTheThreshold_Are16WorklogAnd4EstimateOnlyIssues()
    {
        var below = DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.Category == FakeIssueCategory.BelowMinThreshold).ToArray();

        below.Count(pair => pair.Truth.TargetSource == TargetSource.Worklog).ShouldBe(16);
        below.Count(pair => pair.Truth.TargetSource == TargetSource.Estimate).ShouldBe(4);
        below.ShouldAllBe(pair => pair.Truth.TargetMinutes < 10);
    }

    [Fact]
    public void Demo_SomeCompletedIssuesCarryNeitherAWorklogNorAnEstimate()
    {
        var none = DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.Category == FakeIssueCategory.NoTarget).ToArray();

        none.Length.ShouldBe(12);
        none.ShouldAllBe(pair => pair.Issue.TimeSpentMinutes == null && pair.Issue.OriginalEstimateMinutes == null);
        none.ShouldAllBe(pair => pair.Issue.IsDone);
    }

    [Fact]
    public void Demo_OpenIssues_TenInProgressAndFiveToDo_NeverCompleted_AndNeverLogged()
    {
        var open = DatasetAccess.Open("DEMO").ToArray();

        open.Length.ShouldBe(15);
        open.ShouldAllBe(issue => issue.Resolution == null && issue.CompletedAt == null && issue.TimeSpentMinutes == null);
        open.Count(issue => issue.Changes.Any(change => change.Field == "assignee")).ShouldBe(10);
    }

    [Fact]
    public void Demo_KeysAndExternalIds_AreUniqueAndFollowTheCreationOrder()
    {
        var issues = DatasetAccess.Project("DEMO").Issues;

        issues.Select(issue => issue.Key).ShouldBeUnique();
        issues.Select(issue => issue.ExternalId).ShouldBeUnique();
        issues.Select(issue => issue.Key).ShouldBe(Enumerable.Range(1, 715).Select(n => $"DEMO-{n}"));
        issues.Select(issue => issue.ExternalId).ShouldBe(Enumerable.Range(1, 715).Select(n => (10000 + n).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        issues.Select(issue => issue.CreatedAt).ShouldBe(issues.Select(issue => issue.CreatedAt).Order());
    }

    [Fact]
    public void Small_Has15CompletedAnd3OpenIssues_InTheCategories()
    {
        DatasetAccess.Completed("SMALL").Count().ShouldBe(15);
        DatasetAccess.Open("SMALL").Count().ShouldBe(3);
        Count("SMALL", FakeIssueCategory.Eligible).ShouldBe(12);
        Count("SMALL", FakeIssueCategory.ExcludedResolution).ShouldBe(1);
        Count("SMALL", FakeIssueCategory.BelowMinThreshold).ShouldBe(1);
        Count("SMALL", FakeIssueCategory.NoTarget).ShouldBe(1);
        Count("SMALL", FakeIssueCategory.SnapshotInconsistent).ShouldBe(0);
        Count("SMALL", FakeIssueCategory.Open).ShouldBe(3);
    }

    [Fact]
    public void Small_CompletedIssues_BySourceOfTheTarget_AreWorklog10_Estimate4_None1()
    {
        CountBySource("SMALL", TargetSource.Worklog).ShouldBe(10);
        CountBySource("SMALL", TargetSource.Estimate).ShouldBe(4);
        CountBySource("SMALL", null).ShouldBe(1);
        DatasetAccess.Pairs("SMALL").Count(pair => pair.Truth.Category == FakeIssueCategory.Eligible && pair.Truth.TargetSource == TargetSource.Worklog).ShouldBe(8);
    }

    [Fact]
    public void Small_KeysAreInTheSmallProject()
        => DatasetAccess.Project("SMALL").Issues.Select(issue => issue.Key).ShouldBe(Enumerable.Range(1, 18).Select(n => $"SMALL-{n}"));

    [Fact]
    public void Projects_AreTheTwoOfPlan03()
        => DatasetAccess.Dataset.Projects.Select(project => (project.ExternalId, project.Key, project.Name))
            .ShouldBe([("10001", "DEMO", "Demo Shop"), ("10002", "SMALL", "Small Project")]);

    [Fact]
    public void Demo_StoryPoints_AreMostlyThereAtCreation_SomeSetLater_SomeNever()
    {
        var origins = DatasetAccess.Truth("DEMO").Issues.GroupBy(truth => truth.StoryPointsOrigin).ToDictionary(group => group.Key, group => group.Count());

        origins[StoryPointsOrigin.Creation].ShouldBeGreaterThan(500);
        origins[StoryPointsOrigin.FirstSet].ShouldBeGreaterThan(0);
        origins[StoryPointsOrigin.None].ShouldBeGreaterThan(0);
    }
}
