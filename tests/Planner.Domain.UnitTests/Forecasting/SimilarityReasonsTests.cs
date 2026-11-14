using Planner.Domain.Forecasting.Model;
using Planner.Domain.Forecasting.Similarity;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting;

public class SimilarityReasonsTests
{
    [Fact]
    public void Explain_EverythingShared_ListsTheCodesInTheFixedOrder()
    {
        var request = Request("story", ["ui", "api"], ["y", "x"], 5, ["a", "b", "c"]);
        var issue = Issue("A-1", "story", ["api", "ui"], ["x", "y"], 6, ["c", "a", "b"]);

        var reasons = SimilarityReasons.Explain(request, issue);

        reasons.Select(r => r.Code).ShouldBe(
        [
            SimilarityReasonCode.SameType,
            SimilarityReasonCode.SharedComponent,
            SimilarityReasonCode.SharedComponent,
            SimilarityReasonCode.SharedLabel,
            SimilarityReasonCode.SharedLabel,
            SimilarityReasonCode.SimilarComplexity,
            SimilarityReasonCode.SharedTerms,
        ]);

        // The values are sorted by ordinal comparison, whatever order the sets were built in.
        reasons.Where(r => r.Code == SimilarityReasonCode.SharedComponent).Select(r => r.Value).ShouldBe(["api", "ui"]);
        reasons.Where(r => r.Code == SimilarityReasonCode.SharedLabel).Select(r => r.Value).ShouldBe(["x", "y"]);
        reasons.Single(r => r.Code == SimilarityReasonCode.SharedTerms).Value.ShouldBe("a,b,c");
    }

    [Fact]
    public void Explain_NothingShared_IsEmpty()
        => SimilarityReasons.Explain(Request("story", ["a"], ["l"], 1, ["t", "u"]), Issue("A-1", "bug", ["b"], ["m"], 9, ["v", "w"])).ShouldBeEmpty();

    [Theory]
    [InlineData(5, 5, true)]
    [InlineData(5, 6, true)]
    [InlineData(5, 4, true)]
    [InlineData(5, 7, false)]
    [InlineData(5, 3, false)]
    [InlineData(1, 10, false)]
    public void Explain_Complexity_OnlyWithinOne(int requested, int analog, bool expected)
    {
        var reasons = SimilarityReasons.Explain(Request(type: null, complexity: requested), Issue("A-1", type: null, complexity: analog));

        var reason = reasons.SingleOrDefault(r => r.Code == SimilarityReasonCode.SimilarComplexity);
        (reason is not null).ShouldBe(expected);
        if (expected)
        {
            reason!.Value.ShouldBe(analog.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void Explain_OneSharedTerm_IsNotEnough()
        => SimilarityReasons.Explain(Request(type: null, complexity: null, tokens: ["a", "b"]), Issue("A-1", type: null, complexity: null, tokens: ["a", "c"]))
            .ShouldBeEmpty();

    [Fact]
    public void Explain_TwoSharedTerms_AreListed()
        => SimilarityReasons.Explain(Request(type: null, complexity: null, tokens: ["b", "a"]), Issue("A-1", type: null, complexity: null, tokens: ["a", "b", "c"]))
            .ShouldBe([new SimilarityReason(SimilarityReasonCode.SharedTerms, "a,b")]);

    [Fact]
    public void Explain_ManySharedTerms_ListsTheFirstFiveInOrdinalOrder()
    {
        string[] tokens = ["g", "f", "e", "d", "c", "b", "a"];

        var reasons = SimilarityReasons.Explain(Request(type: null, complexity: null, tokens: tokens), Issue("A-1", type: null, complexity: null, tokens: tokens));

        reasons.Single().Value.ShouldBe("a,b,c,d,e");
    }

    [Fact]
    public void Explain_TypeMissing_IsNotSameType()
        => SimilarityReasons.Explain(Request(type: null, complexity: null), Issue("A-1", type: null, complexity: null)).ShouldBeEmpty();

    [Fact]
    public void Explain_SortsByOrdinalComparison()
    {
        // Ordinal: "B" < "a" < "é"; a culture-aware sort would put "a" before "B".
        var reasons = SimilarityReasons.Explain(
            Request(type: null, complexity: null, components: ["é", "a", "B"]),
            Issue("A-1", type: null, complexity: null, components: ["B", "a", "é"]));

        reasons.Select(r => r.Value).ShouldBe(["B", "a", "é"]);
    }
}
