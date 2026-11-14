using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Similarity;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting;

public class GowerDistanceTests
{
    private const double Tolerance = 1e-12;

    private static readonly Omega Default = ForecastParameters.Default.Omega;

    [Fact]
    public void Compute_PlanExample_GivesTheDistanceAndTheContributions()
    {
        var request = Request("story", components: ["a", "b"], labels: [], complexity: 5, tokens: ["x", "y", "z"]);
        var issue = Issue("A-1", "story", components: ["b", "c"], labels: [], complexity: 7, tokens: ["y", "z", "w"]);

        var result = GowerDistance.Compute(request, issue, Default);

        result.Distance.ShouldBe(0.37777777777777777, Tolerance);
        result.Contribution.Type.ShouldBe(0.0);
        result.Contribution.Labels.ShouldBeNull();
        result.Contribution.Components.ShouldNotBeNull().ShouldBe(0.13333333333333336, Tolerance);
        result.Contribution.Complexity.ShouldNotBeNull().ShouldBe(0.04444444444444444, Tolerance);
        result.Contribution.Text.ShouldNotBeNull().ShouldBe(0.2, Tolerance);

        var sum = result.Contribution.Type!.Value + result.Contribution.Components!.Value
                  + result.Contribution.Complexity!.Value + result.Contribution.Text!.Value;
        sum.ShouldBe(result.Distance, Tolerance);
    }

    [Fact]
    public void Explain_PlanExample_ListsTheReasonsInOrder()
    {
        var request = Request("story", components: ["a", "b"], labels: [], complexity: 5, tokens: ["x", "y", "z"]);
        var issue = Issue("A-1", "story", components: ["b", "c"], labels: [], complexity: 7, tokens: ["y", "z", "w"]);

        // The complexities 5 and 7 are two apart: no similarComplexity.
        SimilarityReasons.Explain(request, issue).ShouldBe(
        [
            new SimilarityReason(SimilarityReasonCode.SameType, null),
            new SimilarityReason(SimilarityReasonCode.SharedComponent, "b"),
            new SimilarityReason(SimilarityReasonCode.SharedTerms, "y,z"),
        ]);
    }

    [Fact]
    public void Compute_NothingToCompare_IsOneWithNoContributions()
    {
        var request = Request(type: null, complexity: null);
        var issue = Issue("A-1", type: null, complexity: null);

        var result = GowerDistance.Compute(request, issue, Default);

        result.Distance.ShouldBe(1.0);
        result.Contribution.ShouldBe(new FeatureContribution(null, null, null, null, null));
    }

    [Fact]
    public void Compute_IdenticalIssues_IsZero()
    {
        var request = Request("bug", ["api"], ["x"], 3, ["a", "b"]);
        var issue = Issue("A-1", "bug", ["api"], ["x"], 3, ["a", "b"]);

        GowerDistance.Compute(request, issue, Default).Distance.ShouldBe(0.0);
    }

    [Fact]
    public void Compute_TextWeightZero_SwitchesTheTextOff()
    {
        var request = Request("story", tokens: ["x", "y"]);
        var issue = Issue("A-1", "story", tokens: ["q", "r"]);

        var withText = GowerDistance.Compute(request, issue, Default);
        var withoutText = GowerDistance.Compute(request, issue, Default with { Text = 0 });

        withText.Contribution.Text.ShouldNotBeNull().ShouldBeGreaterThan(0);
        withoutText.Contribution.Text.ShouldBeNull();
        withoutText.Distance.ShouldBe(0.0, Tolerance);
    }

    [Fact]
    public void Compute_TypeMissingOnOneSide_SkipsTheType()
    {
        var request = Request(type: null, complexity: null);
        var issue = Issue("A-1", "story", complexity: null, components: ["api"]);
        var requestWithComponent = request with { Components = Set("api") };

        var result = GowerDistance.Compute(requestWithComponent, issue, Default);

        result.Contribution.Type.ShouldBeNull();
        result.Contribution.Components.ShouldBe(0.0);
        result.Distance.ShouldBe(0.0);
    }

    [Fact]
    public void Compute_BothSetsEmpty_SkipsLabels_ButOneSidedEmptyIsFullyDissimilar()
    {
        var bothEmpty = GowerDistance.Compute(Request(labels: []), Issue("A-1", labels: []), Default);
        bothEmpty.Contribution.Labels.ShouldBeNull();

        var oneEmpty = GowerDistance.Compute(Request(labels: ["x"]), Issue("A-1", labels: []), Default with { Type = 1, Components = 0, Complexity = 0, Text = 0 });
        oneEmpty.Contribution.Labels.ShouldNotBeNull().ShouldBe(0.5, Tolerance); // type 0, labels 1: (0 + 1) / (1 + 1)
        oneEmpty.Distance.ShouldBe(0.5, Tolerance);
    }

    [Fact]
    public void Compute_EmptyTokensOnOneSide_SkipsTheText()
    {
        var result = GowerDistance.Compute(Request(tokens: []), Issue("A-1", tokens: ["a"]), Default);

        result.Contribution.Text.ShouldBeNull();
    }

    [Fact]
    public void Compute_DifferentTypes_AreFullyDissimilar()
    {
        var result = GowerDistance.Compute(
            Request("story", complexity: null),
            Issue("A-1", "bug", complexity: null),
            Default with { Labels = 0, Components = 0, Complexity = 0, Text = 0 });

        result.Distance.ShouldBe(1.0);
    }

    [Fact]
    public void Compute_ComplexityRange_IsNinths()
    {
        var result = GowerDistance.Compute(
            Request(type: null, complexity: 1),
            Issue("A-1", type: null, complexity: 10),
            Default);

        result.Distance.ShouldBe(1.0, Tolerance);
    }
}
