using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>
/// The "truth" of the generator against the real domain code: the chain that gives the target time (logged time, else the estimate) is
/// applied by the domain's <see cref="TargetTimeResolver"/> to the numbers every generated issue carries, and must give exactly what the
/// generator promised in its truth; the story points of the snapshot likewise through <see cref="StoryPointsResolver"/>.
/// </summary>
public class FakeDatasetTruthTests
{
    public static TheoryData<string> ProjectKeys => ["DEMO", "SMALL"];

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void TargetTime_OfEveryIssue_EqualsTheTruth_WithNoExceptions(string key)
    {
        var mismatches = new List<string>();

        foreach (var (issue, truth) in DatasetAccess.Pairs(key))
        {
            var target = TargetTimeResolver.Resolve(issue.TimeSpentMinutes, issue.OriginalEstimateMinutes);

            if (target?.Minutes != truth.TargetMinutes || target?.Source != truth.TargetSource)
            {
                mismatches.Add($"{issue.Key}: resolver {target} / truth {truth.TargetMinutes} {truth.TargetSource}");
            }
        }

        mismatches.ShouldBeEmpty(string.Join(Environment.NewLine, mismatches.Take(10)));
    }

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void TargetSource_FollowsWhatTheIssueCarries(string key)
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs(key))
        {
            if (issue.TimeSpentMinutes is > 0)
            {
                truth.TargetSource.ShouldBe(TargetSource.Worklog, issue.Key);
                truth.TargetMinutes.ShouldBe(issue.TimeSpentMinutes, issue.Key);
            }
            else if (issue.OriginalEstimateMinutes is > 0)
            {
                truth.TargetSource.ShouldBe(TargetSource.Estimate, issue.Key);
                truth.TargetMinutes.ShouldBe(issue.OriginalEstimateMinutes, issue.Key);
            }
            else
            {
                truth.TargetSource.ShouldBeNull(issue.Key);
                truth.TargetMinutes.ShouldBeNull(issue.Key);
            }
        }
    }

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void Eligibility_OfEveryCompletedIssue_FollowsTheCategoryOfTheTruth(string key)
    {
        var settings = Planner.Domain.Projects.EligibilitySettings.Default;

        foreach (var (issue, truth) in DatasetAccess.Pairs(key))
        {
            var target = TargetTimeResolver.Resolve(issue.TimeSpentMinutes, issue.OriginalEstimateMinutes);
            var (eligible, reason) = EligibilityPolicy.Evaluate(
                new IssueFacts(issue.IsDone, issue.CompletedAt, target?.Minutes, issue.Resolution, issue.SnapshotQuality),
                settings);

            eligible.ShouldBe(truth.Category == FakeIssueCategory.Eligible, issue.Key);
            reason.ShouldBe(truth.Category switch
            {
                FakeIssueCategory.Eligible => null,
                FakeIssueCategory.ExcludedResolution => IneligibleReason.ExcludedResolution,
                FakeIssueCategory.BelowMinThreshold => IneligibleReason.BelowMinThreshold,
                FakeIssueCategory.NoTarget => IneligibleReason.NoTarget,
                FakeIssueCategory.SnapshotInconsistent => IneligibleReason.SnapshotInconsistent,
                _ => IneligibleReason.NotCompleted,
            }, issue.Key);
        }
    }

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void StoryPointsOfTheSnapshot_FollowTheTruth(string key)
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs(key))
        {
            var changes = issue.Changes
                .Where(change => change.Field == "storyPoints")
                .Select(change => (change.At, Value: decimal.TryParse(change.To, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) ? (decimal?)v : null))
                .ToArray();

            StoryPointsResolver.Resolve(issue.InitialStoryPoints, changes).Origin.ShouldBe(truth.StoryPointsOrigin, issue.Key);
        }
    }

    [Theory]
    [MemberData(nameof(ProjectKeys))]
    public void AnEstimate_IsUsuallyLowerThanTheEffort_SoAnEstimateOnlyPoolShiftsDown(string key)
    {
        // Issues that carry both a worklog and an estimate: the estimate is the effort with a planning error (about 0.78 of it on the median).
        var pairs = DatasetAccess.Pairs(key)
            .Where(pair => pair.Issue.TimeSpentMinutes is > 0 && pair.Issue.OriginalEstimateMinutes is > 0 && pair.Truth.Category == FakeIssueCategory.Eligible)
            .Select(pair => (double)pair.Issue.OriginalEstimateMinutes!.Value / pair.Issue.TimeSpentMinutes!.Value)
            .Order()
            .ToArray();

        if (pairs.Length >= 5)
        {
            pairs[pairs.Length / 2].ShouldBeLessThan(1.0);
        }
    }
}
