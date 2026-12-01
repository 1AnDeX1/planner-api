using Planner.Domain.Forecasting.Clustering;
using Planner.Domain.Forecasting.Similarity;
using Planner.Domain.Forecasting.Statistics;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting;

[Trait("UC", "UC-02")]
public class SimilarityTests
{
    [Fact]
    public void CosineOfSets_BackendApiAgainstBackendDb_IsOneHalf()
        => Cosine.OfSets(Set("backend", "api"), Set("backend", "db")).ShouldBe(0.5, 1e-12);

    [Fact]
    public void CosineOfSets_EmptyOnEitherSide_IsZero()
    {
        Cosine.OfSets(Set(), Set("a")).ShouldBe(0.0);
        Cosine.OfSets(Set("a"), Set()).ShouldBe(0.0);
        Cosine.OfSets(Set(), Set()).ShouldBe(0.0);
    }

    [Fact]
    public void AreaPrefixes_AnAreaPathBecomesAllOfItsPrefixes()
        => AreaPrefixes.Of([@"Planner\Backend\API"])
            .OrderBy(x => x, StringComparer.Ordinal)
            .ShouldBe([@"Planner", @"Planner\Backend", @"Planner\Backend\API"]);

    [Fact]
    public void AreaPrefixes_AFlatComponentHasOnePrefix()
        => AreaPrefixes.Of(["checkout"]).ShouldBe(["checkout"]);

    [Fact]
    public void AreaPrefixes_SiblingsOfTheSameBranch_HaveCosineTwoThirds()
    {
        var left = AreaPrefixes.Of([@"Planner\Backend\API"]);
        var right = AreaPrefixes.Of([@"Planner\Backend\БД"]);

        Cosine.OfSets(left, right).ShouldBe(2.0 / 3.0, 1e-12);
    }

    [Fact]
    public void AreaPrefixes_ADifferentBranch_HasCosineOneThird()
    {
        var left = AreaPrefixes.Of([@"Planner\Backend\API"]);
        var right = AreaPrefixes.Of([@"Planner\Frontend\Звіти"]);

        Cosine.OfSets(left, right).ShouldBe(1.0 / 3.0, 1e-12);
    }

    [Fact]
    public void Combine_ThreeBlocks_GivesTheWeightedSumOfTheCosines()
    {
        // Unit vectors with the cosines 0.62 (text), 0.5 (labels) and 1 (area), built directly.
        static SparseVector Pair(double cosine, bool second)
            => second
                ? new SparseVector([0, 1], [cosine, Math.Sqrt(1 - (cosine * cosine))])
                : new SparseVector([0], [1.0]);

        var left = BlockVectorizer.Combine(Pair(0.62, false), Pair(0.5, false), new SparseVector([0], [1.0]), 2, 2, 0.6, 0.2, 0.2);
        var right = BlockVectorizer.Combine(Pair(0.62, true), Pair(0.5, true), new SparseVector([0], [1.0]), 2, 2, 0.6, 0.2, 0.2);

        left.Norm().ShouldBe(1.0, 1e-12);
        right.Norm().ShouldBe(1.0, 1e-12);
        SparseVector.Dot(left, right).ShouldBe(0.672, 1e-9);
    }

    [Fact]
    public void Combine_AnEmptyBlock_TakesNoPartAndTheOthersAreRescaled()
    {
        var text = new SparseVector([0], [1.0]);
        var labels = new SparseVector([0], [1.0]);

        var combined = BlockVectorizer.Combine(text, labels, SparseVector.Empty, 1, 1, 0.6, 0.2, 0.2);

        combined.Norm().ShouldBe(1.0, 1e-12);
        // 0.6 and 0.2 are all that is left: (√0.6, √0.2) / √0.8.
        combined.Values[0].ShouldBe(Math.Sqrt(0.6 / 0.8), 1e-12);
    }

    [Fact]
    public void Combine_AZeroWeight_LeavesTheBlockOut()
    {
        var combined = BlockVectorizer.Combine(
            new SparseVector([0], [1.0]),
            new SparseVector([0], [1.0]),
            new SparseVector([0], [1.0]),
            1,
            1,
            1.0,
            0.0,
            0.0);

        combined.Count.ShouldBe(1);
        combined.Values[0].ShouldBe(1.0, 1e-12);
    }

    [Fact]
    public void TextBlock_WeightsAreTheLogarithmicFrequencyTimesTheInverseDocumentFrequency()
    {
        var vocabulary = new Vocabulary(["rare", "common"]);
        // The idf is aligned with the vocabulary, whose order is ordinal: common = 0, rare = 1.
        double[] idf = [BlockVectorizer.InverseDocumentFrequency(10, 10), BlockVectorizer.InverseDocumentFrequency(10, 1)];

        var block = BlockVectorizer.TextBlock(["rare", "rare", "rare", "common", "unknown"], vocabulary, idf);

        var common = (1 + Math.Log(1)) * idf[0];
        var rare = (1 + Math.Log(3)) * idf[1];
        var norm = Math.Sqrt((common * common) + (rare * rare));
        block.Values[0].ShouldBe(common / norm, 1e-12);
        block.Values[1].ShouldBe(rare / norm, 1e-12);
        block.Norm().ShouldBe(1.0, 1e-12);
    }

    [Fact]
    public void InverseDocumentFrequency_IsOneForATermEveryIssueHas()
        => BlockVectorizer.InverseDocumentFrequency(50, 50).ShouldBe(1.0 + Math.Log(51.0 / 51.0), 1e-15);

    [Fact]
    public void Percentile_NineTimes_MatchesTheDefinition()
    {
        int[] times = [45, 60, 75, 90, 90, 120, 150, 180, 360];

        Percentile.Compute(times, 0.15).ShouldBe(63.0, 1e-9);
        Percentile.Compute(times, 0.50).ShouldBe(90.0, 1e-9);
        Percentile.Compute(times, 0.85).ShouldBe(174.0, 1e-9);
        Percentile.Compute(times, 0.0).ShouldBe(45.0);
        Percentile.Compute(times, 1.0).ShouldBe(360.0);
    }

    [Fact]
    public void Percentile_OneValue_IsThatValue()
        => Percentile.Compute([42], 0.85).ShouldBe(42.0);

    [Theory]
    [InlineData(2.5, 3)]
    [InlineData(2.49999, 2)]
    [InlineData(0.5, 1)]
    [InlineData(0.0, 0)]
    public void RoundHalfAwayFromZero_RoundsTheMiddleUp(double value, int expected)
        => Percentile.RoundHalfAwayFromZero(value).ShouldBe(expected);
}
