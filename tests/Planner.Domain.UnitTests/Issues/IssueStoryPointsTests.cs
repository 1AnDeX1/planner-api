using Planner.Domain.Issues;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Builders.IssueBuilder;

namespace Planner.Domain.UnitTests.Issues;

public class IssueStoryPointsTests
{
    private static readonly ComplexityMapping ByThree = ComplexityMapping.Create(
        ComplexitySource.Manual,
        Now,
        [new ComplexityRule(0, 3, 2), new ComplexityRule(4, 99999.99m, 8)]);

    private static readonly CreationSnapshot Snapshot = new("Bug", ["Backend"], ["csv"], "Export fails", "Large files");

    private static Issue WithFeatures(decimal? storyPointsAtWork, int mappingVersion = 1)
    {
        var issue = NewIssue();
        issue.ReplaceFeatures(IssueFeaturesBuilder.Build(Snapshot, storyPointsAtWork, ByThree, mappingVersion, Now));
        return issue;
    }

    [Fact]
    public void UpdateStoryPointsAtWork_ReplacesThePointsAndRecomputesTheComplexityAndItsVersion()
    {
        var issue = WithFeatures(2m);
        issue.Features!.Complexity.ShouldBe(2);

        issue.UpdateStoryPointsAtWork(8m, ByThree, version: 3);

        issue.Features.StoryPoints.ShouldBe(8m);
        issue.Features.Complexity.ShouldBe(8);
        issue.Features.ComplexityMappingVersion.ShouldBe(3);
    }

    [Fact]
    public void UpdateStoryPointsAtWork_ToNoValue_ClearsTheComplexity()
    {
        var issue = WithFeatures(2m);

        issue.UpdateStoryPointsAtWork(null, ByThree, version: 1);

        issue.Features!.StoryPoints.ShouldBeNull();
        issue.Features.Complexity.ShouldBeNull();
    }

    [Fact]
    public void UpdateStoryPointsAtWork_KeepsTheRestOfTheSnapshot()
    {
        var issue = WithFeatures(2m);
        var before = issue.Features!;

        issue.UpdateStoryPointsAtWork(5m, ByThree, version: 2);

        var after = issue.Features!;
        after.IssueType.ShouldBe(before.IssueType);
        after.Components.ShouldBe(before.Components);
        after.Labels.ShouldBe(before.Labels);
        after.Summary.ShouldBe(before.Summary);
        after.Description.ShouldBe(before.Description);
        after.Tokens.ShouldBe(before.Tokens);
        after.FeatureVersion.ShouldBe(before.FeatureVersion);
        after.BuiltAt.ShouldBe(before.BuiltAt);
    }

    [Fact]
    public void UpdateStoryPointsAtWork_WithoutASnapshot_DoesNothing()
    {
        var issue = NewIssue();

        issue.UpdateStoryPointsAtWork(5m, ByThree, version: 2);

        issue.Features.ShouldBeNull();
    }

    [Fact]
    public void UpdateStoryPointsAtWork_DoesNotChangeTheDerivedValues()
    {
        var issue = WithTimeline(NewIssue(), null, (Mon(10), InProgress), (Mon(16), Done));
        issue.ReplaceFeatures(IssueFeaturesBuilder.Build(Snapshot, 2m, ByThree, 1, Now));
        issue.Recalculate(Context(), Now);
        var (minutes, eligible, completedAt) = (issue.ActiveMinutes, issue.IsEligible, issue.CompletedAt);

        issue.UpdateStoryPointsAtWork(8m, ByThree, version: 2);

        (issue.ActiveMinutes, issue.IsEligible, issue.CompletedAt).ShouldBe((minutes, eligible, completedAt));
    }
}
