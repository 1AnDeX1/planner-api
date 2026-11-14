using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>The exact make-up of the two demo projects (plan 05, 5.2) and the rough shape of their distributions.</summary>
public class FakeDatasetCompositionTests
{
    private static int Count(string key, FakeIssueCategory category)
        => DatasetAccess.Truth(key).CountByCategory(category);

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
        Count("DEMO", FakeIssueCategory.NoInWorkTime).ShouldBe(12);
        Count("DEMO", FakeIssueCategory.SnapshotInconsistent).ShouldBe(4);
        Count("DEMO", FakeIssueCategory.Open).ShouldBe(15);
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
    public void Demo_HasTwentyReopenedAndTwentyFiveThroughInTesting_InDisjointSetsOfEligibleIssues()
    {
        var reopened = DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.Reopened).ToArray();
        var historical = DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.UsesHistoricalStatus).ToArray();

        reopened.Length.ShouldBe(20);
        historical.Length.ShouldBe(25);
        reopened.Select(pair => pair.Issue.Key).Intersect(historical.Select(pair => pair.Issue.Key)).ShouldBeEmpty();
        reopened.ShouldAllBe(pair => pair.Truth.Category == FakeIssueCategory.Eligible);
        historical.ShouldAllBe(pair => pair.Truth.Category == FakeIssueCategory.Eligible);
    }

    [Fact]
    public void Truth_ReopenedAndHistoricalFlags_MatchTheChangesOfTheIssue()
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs("DEMO"))
        {
            var doneMoves = issue.Changes.Count(change => change.Field == TrackerFields.Status && change.ToId == DatasetAccess.DoneId);
            var inTestingMoves = issue.Changes.Count(change => change.Field == TrackerFields.Status && change.ToId == DatasetAccess.InTestingId);

            (doneMoves > 1).ShouldBe(truth.Reopened, issue.Key);
            (inTestingMoves > 0).ShouldBe(truth.UsesHistoricalStatus, issue.Key);
        }
    }

    [Fact]
    public void Demo_OpenIssues_TenInProgressAndFiveToDo_NeverListedAsCompleted()
    {
        var open = DatasetAccess.Open("DEMO").ToArray();

        open.Count(issue => issue.CurrentStatus.ExternalId == "2").ShouldBe(10);
        open.Count(issue => issue.CurrentStatus.ExternalId == "1").ShouldBe(5);
        open.ShouldAllBe(issue => issue.Resolution == null && issue.CompletedAt() == null);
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
    public void Small_Has15CompletedAnd3OpenIssues_InTheFourCategories()
    {
        DatasetAccess.Completed("SMALL").Count().ShouldBe(15);
        DatasetAccess.Open("SMALL").Count().ShouldBe(3);
        Count("SMALL", FakeIssueCategory.Eligible).ShouldBe(12);
        Count("SMALL", FakeIssueCategory.ExcludedResolution).ShouldBe(1);
        Count("SMALL", FakeIssueCategory.BelowMinThreshold).ShouldBe(1);
        Count("SMALL", FakeIssueCategory.NoInWorkTime).ShouldBe(1);
        Count("SMALL", FakeIssueCategory.SnapshotInconsistent).ShouldBe(0);
        Count("SMALL", FakeIssueCategory.Open).ShouldBe(3);
    }

    [Fact]
    public void Small_KeysAreInTheSmallProject()
        => DatasetAccess.Project("SMALL").Issues.Select(issue => issue.Key).ShouldBe(Enumerable.Range(1, 18).Select(n => $"SMALL-{n}"));

    [Fact]
    public void Projects_AreTheTwoOfPlan03_WithTheSixListedStatuses()
    {
        DatasetAccess.Dataset.Projects.Select(project => (project.ExternalId, project.Key, project.Name))
            .ShouldBe([("10001", "DEMO", "Demo Shop"), ("10002", "SMALL", "Small Project")]);

        foreach (var project in DatasetAccess.Dataset.Projects)
        {
            // "In Testing" (id 7) is a historical status: issues pass through it, the project does not list it.
            project.Statuses.Select(status => status.ExternalId).ShouldBe(["1", "2", "3", "4", "5", "6"]);
        }
    }

    [Fact]
    public void SnapshotQuality_IsInconsistentExactlyForTheInconsistentCategory_AndMostlyReliableOtherwise()
    {
        var demo = DatasetAccess.Pairs("DEMO").ToArray();

        demo.Where(pair => pair.Issue.SnapshotQuality == SnapshotQuality.Inconsistent).Select(pair => pair.Truth.Category)
            .ShouldAllBe(category => category == FakeIssueCategory.SnapshotInconsistent);
        demo.Count(pair => pair.Issue.SnapshotQuality == SnapshotQuality.Inconsistent).ShouldBe(4);

        var eligible = demo.Where(pair => pair.Truth.Category == FakeIssueCategory.Eligible).Select(pair => pair.Issue.SnapshotQuality).ToArray();
        ShareOf(eligible, SnapshotQuality.Reliable).ShouldBe(0.90, 0.05);
        ShareOf(eligible, SnapshotQuality.Reconstructed).ShouldBe(0.08, 0.04);
        eligible.ShouldContain(SnapshotQuality.Unknown);
    }

    [Fact]
    public void BelowMinThreshold_IssuesSpendOneToNineWorkingMinutes_AndNoInWorkIssuesNone()
    {
        DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.Category == FakeIssueCategory.BelowMinThreshold)
            .ShouldAllBe(pair => pair.Truth.ActiveMinutes >= 1 && pair.Truth.ActiveMinutes <= 9);
        DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.Category == FakeIssueCategory.NoInWorkTime)
            .ShouldAllBe(pair => pair.Truth.ActiveMinutes == 0
                && pair.Issue.Changes.Count(change => change.Field == TrackerFields.Status) == 1);
        DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.Category is FakeIssueCategory.Eligible or FakeIssueCategory.ExcludedResolution)
            .ShouldAllBe(pair => pair.Truth.ActiveMinutes >= 20);
    }

    // ---- Distributions (rough: the plan asks only for the order of magnitude)

    [Fact]
    public void MedianActiveTime_StoryIsAboveTaskIsAboveBug()
    {
        double Median(string type)
        {
            var sorted = DatasetAccess.Pairs("DEMO")
                .Where(pair => pair.Truth.Category == FakeIssueCategory.Eligible && pair.Issue.IssueType == type)
                .Select(pair => (double)pair.Truth.ActiveMinutes)
                .Order()
                .ToArray();

            return sorted[sorted.Length / 2];
        }

        var story = Median("Story");
        var task = Median("Task");
        var bug = Median("Bug");

        story.ShouldBeGreaterThan(task);
        task.ShouldBeGreaterThan(bug);
    }

    [Fact]
    public void IssueTypes_FollowTheWeightsOfThePlan()
    {
        var issues = DatasetAccess.Project("DEMO").Issues;

        issues.Select(issue => issue.IssueType).Distinct().Order().ShouldBe(["Bug", "Story", "Task"]);
        Share(issues, issue => issue.IssueType == "Bug").ShouldBe(0.30, 0.06);
        Share(issues, issue => issue.IssueType == "Story").ShouldBe(0.50, 0.06);
        Share(issues, issue => issue.IssueType == "Task").ShouldBe(0.20, 0.06);
    }

    [Fact]
    public void Demo_UkrainianShare_IsAboutThirtyPercent()
        => Share(DatasetAccess.Project("DEMO").Issues, issue => issue.IsUkrainian()).ShouldBe(0.30, 0.05);

    [Fact]
    public void Demo_EstimateShare_IsAboutSeventyPercent()
        => Share(DatasetAccess.Project("DEMO").Issues, issue => issue.OriginalEstimateMinutes is not null).ShouldBe(0.70, 0.05);

    [Fact]
    public void Demo_StoryPointsMissingShare_IsAboutFifteenPercent()
        => Share(DatasetAccess.Project("DEMO").Issues, issue => issue.StoryPoints is null).ShouldBe(0.15, 0.04);

    [Fact]
    public void Estimates_AreMultiplesOfFifteenMinutes_OfAtLeastFifteen()
        => DatasetAccess.Project("DEMO").Issues.Where(issue => issue.OriginalEstimateMinutes is not null)
            .ShouldAllBe(issue => issue.OriginalEstimateMinutes >= 15 && issue.OriginalEstimateMinutes % 15 == 0);

    [Fact]
    public void StoryPoints_FollowTheScale_AndAFewChangeWhenWorkStarts()
    {
        decimal[] scale = [1, 2, 3, 5, 8, 13];
        var issues = DatasetAccess.Project("DEMO").Issues;

        issues.Where(issue => issue.StoryPoints is not null).ShouldAllBe(issue => scale.Contains(issue.StoryPoints!.Value));
        issues.Where(issue => issue.InitialStoryPoints is not null).ShouldAllBe(issue => scale.Contains(issue.InitialStoryPoints!.Value));

        var changed = issues.Where(issue => issue.Changes.Any(change => change.Field == TrackerFields.StoryPoints)).ToArray();
        changed.Length.ShouldBeInRange(10, 60);
        foreach (var issue in changed)
        {
            var change = issue.Changes.Single(c => c.Field == TrackerFields.StoryPoints);
            decimal.Parse(change.From!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(issue.InitialStoryPoints!.Value, issue.Key);
            decimal.Parse(change.To!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(issue.StoryPoints!.Value, issue.Key);
            change.At.ShouldBe(issue.Changes.First(c => c.Field == TrackerFields.Status && c.ToId == "2").At, issue.Key);
        }
    }

    [Fact]
    public void Complexity_IsInTheRangeOfTheScale_WithTheShapeOfTheWeights()
    {
        var truth = DatasetAccess.Truth("DEMO").Issues;

        truth.ShouldAllBe(t => t.Complexity >= 1 && t.Complexity <= 10);
        // Weights 8,14,18,18,14,10,8,5,3,2: the middle is the most common, the top the rarest.
        truth.Count(t => t.Complexity is 3 or 4).ShouldBeGreaterThan(truth.Count(t => t.Complexity is 9 or 10) * 3);
    }

    [Fact]
    public void Themes_AreSpreadOverAllTwelve()
        => DatasetAccess.Truth("DEMO").Issues.GroupBy(t => t.Theme).Select(group => group.Key).Order()
            .ShouldBe(Themes.All.Select(theme => theme.Name).Order());

    // ---- Texts

    [Fact]
    public void SameThemeAndLanguage_ShareAtLeastTwoSummaryTokens_InNinetyPercentOfPairs()
    {
        var groups = DatasetAccess.Pairs("DEMO")
            .GroupBy(pair => (pair.Truth.Theme, Ukrainian: pair.Issue.IsUkrainian()))
            .Where(group => group.Count() >= 2)
            .OrderBy(group => group.Key.Theme).ThenBy(group => group.Key.Ukrainian)
            .Select(group => group.ToArray())
            .ToArray();
        var rng = new Pcg32(7, 1);

        var enough = 0;
        for (var i = 0; i < 100; i++)
        {
            var group = groups[rng.NextInt(groups.Length)];
            var first = rng.NextInt(group.Length);
            var second = (first + 1 + rng.NextInt(group.Length - 1)) % group.Length;

            if (SharedTokens(group[first].Issue, group[second].Issue) >= 2)
            {
                enough++;
            }
        }

        enough.ShouldBeGreaterThanOrEqualTo(90);
    }

    [Fact]
    public void DifferentThemes_ShareAtMostOneSummaryToken_InNinetyPercentOfPairs()
    {
        var pairs = DatasetAccess.Pairs("DEMO").ToArray();
        var rng = new Pcg32(9, 2);

        var few = 0;
        var tried = 0;
        while (tried < 100)
        {
            var first = pairs[rng.NextInt(pairs.Length)];
            var second = pairs[rng.NextInt(pairs.Length)];
            if (first.Truth.Theme == second.Truth.Theme)
            {
                continue;
            }

            tried++;
            if (SharedTokens(first.Issue, second.Issue) <= 1)
            {
                few++;
            }
        }

        few.ShouldBeGreaterThanOrEqualTo(90);
    }

    [Fact]
    public void Descriptions_HaveOneToThreeSentences_AndTheSnapshotRepeatsTheCurrentText()
    {
        foreach (var issue in DatasetAccess.Project("DEMO").Issues)
        {
            var sentences = issue.DescriptionPlain.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            sentences.Length.ShouldBeInRange(1, 3, issue.Key);
            issue.Snapshot.Summary.ShouldBe(issue.Summary);
            issue.Snapshot.Description.ShouldBe(issue.DescriptionPlain);
            issue.Snapshot.IssueType.ShouldBe(issue.IssueType);
            issue.Snapshot.Components.ShouldBe(issue.Components);
            issue.Snapshot.Labels.ShouldBe(issue.Labels);
        }
    }

    [Fact]
    public void Component_IsTheThemeName_AndLabelsComeFromTheTheme()
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs("DEMO"))
        {
            var theme = Themes.All.Single(t => t.Name == truth.Theme);

            issue.Components.ShouldBe([theme.Name], issue.Key);
            issue.Labels.Count.ShouldBeInRange(1, 3, issue.Key);
            issue.Labels.ShouldAllBe(label => theme.Labels.Contains(label), issue.Key);
            issue.Labels.ShouldBeUnique(issue.Key);
        }
    }

    // ---- Speed

    [Fact]
    public void Generate_BothProjects_TakesLessThanTwoSeconds()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var dataset = FakeDataset.Generate();

        watch.Stop();
        dataset.Projects.Count.ShouldBe(2);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));
    }

    private static double ShareOf(SnapshotQuality[] values, SnapshotQuality value) => (double)values.Count(v => v == value) / values.Length;

    private static double Share(IReadOnlyCollection<TrackerIssue> issues, Func<TrackerIssue, bool> predicate)
        => (double)issues.Count(predicate) / issues.Count;

    private static int SharedTokens(TrackerIssue first, TrackerIssue second)
        => Planner.Domain.Text.Tokenizer.Tokenize(first.Summary, null).Intersect(Planner.Domain.Text.Tokenizer.Tokenize(second.Summary, null)).Count();
}
