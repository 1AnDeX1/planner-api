using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Text;

namespace Planner.Domain.UnitTests.Issues;

public class IssueFeaturesBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly ComplexityMapping Mapping = ComplexityMapping.Create(
        ComplexitySource.Manual,
        Now,
        [new ComplexityRule(0, 2, 2), new ComplexityRule(3, 5, 5), new ComplexityRule(6, 99999.99m, 9)]);

    private static CreationSnapshot Snapshot(
        string issueType = "Bug",
        string[]? components = null,
        string[]? labels = null,
        string summary = "Export report to CSV fails",
        string description = "Large files only")
        => new(issueType, components ?? [], labels ?? [], summary, description);

    private static IssueFeatures Build(CreationSnapshot? snapshot = null, decimal? storyPoints = 4m, ComplexityMapping? mapping = null, int version = 3)
        => IssueFeaturesBuilder.Build(snapshot ?? Snapshot(), new StoryPointsAtCreation(storyPoints, storyPoints is null ? StoryPointsOrigin.None : StoryPointsOrigin.Creation), mapping ?? Mapping, version, Now);

    [Fact]
    public void Build_IssueType_IsTrimmedAndLowered()
        => Build(Snapshot(issueType: "  Bug Report ")).IssueType.ShouldBe("bug report");

    [Fact]
    public void Build_Labels_AreTrimmedLoweredDeduplicatedAndSorted()
        => Build(Snapshot(labels: [" Zeta", "alpha", "ALPHA ", "", "  ", "beta"])).Labels.ShouldBe(["alpha", "beta", "zeta"]);

    [Fact]
    public void Build_Components_AreTrimmedLoweredDeduplicatedAndSorted()
        => Build(Snapshot(components: ["UI", " api", "Api", "backend", ""])).Components.ShouldBe(["api", "backend", "ui"]);

    [Fact]
    public void Build_Sorting_IsOrdinal()
        => Build(Snapshot(labels: ["b", "a", "B", "Z", "é", "e"])).Labels.ShouldBe(["a", "b", "e", "z", "é"]);

    [Fact]
    public void Build_NoLabelsOrComponents_AreEmpty()
    {
        var features = Build();

        features.Labels.ShouldBeEmpty();
        features.Components.ShouldBeEmpty();
    }

    [Fact]
    public void Build_Tokens_AreTheTokenizerOutputOfSummaryAndDescription()
    {
        var features = Build(Snapshot(summary: "Export report to CSV fails", description: "Large files only"));

        features.Tokens.ShouldBe(Tokenizer.Tokenize("Export report to CSV fails", "Large files only"));
        features.Tokens.ShouldBe(["export", "report", "csv", "fails", "large", "files", "only"]);
    }

    [Fact]
    public void Build_SummaryAndDescription_AreKeptAsWritten()
    {
        var features = Build(Snapshot(summary: "Export Report", description: "Some Text"));

        features.Summary.ShouldBe("Export Report");
        features.Description.ShouldBe("Some Text");
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 5)]
    [InlineData(5, 5)]
    [InlineData(8, 9)]
    public void Build_Complexity_ComesFromTheMapping(int storyPoints, int expected)
        => Build(storyPoints: storyPoints).Complexity.ShouldBe(expected);

    [Fact]
    public void Build_NoStoryPoints_HasNoComplexity()
    {
        var features = Build(storyPoints: null);

        features.StoryPoints.ShouldBeNull();
        features.Complexity.ShouldBeNull();
    }

    [Fact]
    public void Build_StoryPointsOutsideEveryRange_HaveNoComplexity()
        => Build(storyPoints: 2.5m).Complexity.ShouldBeNull();

    [Fact]
    public void Build_EmptyMapping_HasNoComplexity()
        => Build(mapping: ComplexityMapping.Empty).Complexity.ShouldBeNull();

    [Fact]
    public void Build_StoresVersionsAndTime()
    {
        var features = Build(version: 7, storyPoints: 4m);

        features.FeatureVersion.ShouldBe(IssueFeatures.CurrentVersion);
        features.ComplexityMappingVersion.ShouldBe(7);
        features.StoryPoints.ShouldBe(4m);
        features.BuiltAt.ShouldBe(Now);
    }

    [Fact]
    public void CurrentVersion_EqualsTheTokenizerVersion()
    {
        IssueFeatures.CurrentVersion.ShouldBe(Tokenizer.Version);
        IssueFeatures.CurrentVersion.ShouldBe(1);
    }

    [Fact]
    public void WithComplexity_RecomputesFromTheStoredStoryPoints()
    {
        var features = Build(storyPoints: 4m);
        var newMapping = ComplexityMapping.Create(ComplexitySource.Manual, Now, [new ComplexityRule(0, 99999.99m, 10)]);

        var updated = features.WithComplexity(newMapping, 8);

        updated.Complexity.ShouldBe(10);
        updated.ComplexityMappingVersion.ShouldBe(8);
        updated.StoryPoints.ShouldBe(4m);
        updated.Tokens.ShouldBe(features.Tokens);
        features.Complexity.ShouldBe(5);
        features.ComplexityMappingVersion.ShouldBe(3);
    }
}
