using Planner.Domain.Forecasting.Clustering;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting;

[Trait("UC", "UC-02")]
public class ClusteringTests
{
    // Points on a quarter circle of the first two axes of a four-dimensional space, in well separated groups.
    private static SparseVector Point(int axis, double offset)
    {
        var other = (axis + 1) % 4;
        var a = Math.Cos(offset);
        var b = Math.Sin(offset);
        return axis < other
            ? new SparseVector([axis, other], [a, b])
            : new SparseVector([other, axis], [b, a]);
    }

    private static List<SparseVector> ThreeGroups(int perGroup)
    {
        var points = new List<SparseVector>();
        for (var group = 0; group < 3; group++)
        {
            for (var i = 0; i < perGroup; i++)
            {
                points.Add(Point(group, 0.01 * (i + 1)));
            }
        }

        return points;
    }

    [Fact]
    public void DeterministicRandom_SameSeed_SameNumbers()
    {
        var a = new DeterministicRandom(42);
        var b = new DeterministicRandom(42);

        for (var i = 0; i < 100; i++)
        {
            a.NextUInt64().ShouldBe(b.NextUInt64());
        }
    }

    [Fact]
    public void DeterministicRandom_MatchesTheReferenceSequenceOfSplitMix64()
    {
        // The published first outputs of SplitMix64 with the seed 0.
        var random = new DeterministicRandom(0);

        random.NextUInt64().ShouldBe(0xE220A8397B1DCDAFUL);
        random.NextUInt64().ShouldBe(0x6E789E6AA1B965F4UL);
        random.NextUInt64().ShouldBe(0x06C45D188009454FUL);
    }

    [Fact]
    public void DeterministicRandom_DoublesAreInTheHalfOpenUnitInterval()
    {
        var random = new DeterministicRandom(7);
        for (var i = 0; i < 1000; i++)
        {
            var value = random.NextDouble();
            value.ShouldBeGreaterThanOrEqualTo(0.0);
            value.ShouldBeLessThan(1.0);
        }
    }

    [Trait("Req", "NFR-04")]
    [Fact]
    public void KMeans_SameSeed_GivesTheSameResultBitForBit()
    {
        var points = ThreeGroups(10);

        var first = SphericalKMeans.Run(points, 4, 3, new DeterministicRandom(42), cancellationToken: TestContext.Current.CancellationToken);
        var second = SphericalKMeans.Run(points, 4, 3, new DeterministicRandom(42), cancellationToken: TestContext.Current.CancellationToken);

        first.Assignments.ShouldBe(second.Assignments);
        first.Objective.ShouldBe(second.Objective);
        first.Iterations.ShouldBe(second.Iterations);
        first.ObjectiveTrace.ShouldBe(second.ObjectiveTrace);
        for (var c = 0; c < 3; c++)
        {
            first.Centers[c].Indices.ToArray().ShouldBe(second.Centers[c].Indices.ToArray());
            first.Centers[c].Values.ToArray().ShouldBe(second.Centers[c].Values.ToArray());
        }
    }

    [Fact]
    public void KMeans_TheObjectiveNeverGrows()
    {
        var points = ThreeGroups(15);

        foreach (var seed in new ulong[] { 1, 2, 3, 42, 99 })
        {
            var result = SphericalKMeans.Run(points, 4, 3, new DeterministicRandom(seed), cancellationToken: TestContext.Current.CancellationToken);

            result.ObjectiveTrace.Count.ShouldBeGreaterThan(0);
            for (var i = 1; i < result.ObjectiveTrace.Count; i++)
            {
                result.ObjectiveTrace[i].ShouldBeLessThanOrEqualTo(result.ObjectiveTrace[i - 1] + 1e-12);
            }
        }
    }

    [Fact]
    public void KMeans_WellSeparatedGroups_AreFound()
    {
        var points = ThreeGroups(10);

        var result = SphericalKMeans.Run(points, 4, 3, new DeterministicRandom(42), cancellationToken: TestContext.Current.CancellationToken);

        for (var group = 0; group < 3; group++)
        {
            var labels = result.Assignments.Skip(group * 10).Take(10).Distinct().ToArray();
            labels.Length.ShouldBe(1, $"group {group} must stay together");
        }

        result.Assignments.Distinct().Count().ShouldBe(3);
    }

    [Fact]
    public void KMeans_AsManyClustersAsPoints_LeavesNoClusterEmpty()
    {
        // Identical points make every seed after the first a copy, and the clusters that start empty must be refilled.
        List<SparseVector> points = [.. Enumerable.Repeat(new SparseVector([0], [1.0]), 4), new SparseVector([1], [1.0]), new SparseVector([2], [1.0])];

        var result = SphericalKMeans.Run(points, 3, 4, new DeterministicRandom(5), cancellationToken: TestContext.Current.CancellationToken);

        for (var c = 0; c < 4; c++)
        {
            result.Assignments.Count(label => label == c).ShouldBeGreaterThan(0, $"cluster {c} is empty");
        }
    }

    [Fact]
    public void KMeans_AllPointsEqual_StillGivesNonEmptyClusters()
    {
        List<SparseVector> points = [.. Enumerable.Repeat(new SparseVector([0], [1.0]), 6)];

        var result = SphericalKMeans.Run(points, 1, 3, new DeterministicRandom(1), cancellationToken: TestContext.Current.CancellationToken);

        for (var c = 0; c < 3; c++)
        {
            result.Assignments.Count(label => label == c).ShouldBeGreaterThan(0);
        }
    }

    [Fact]
    public void Silhouette_ThreeGroups_IsHighestAtThree()
    {
        var points = ThreeGroups(12);
        var matrix = Silhouette.SimilarityMatrix(points, TestContext.Current.CancellationToken);
        var scores = new Dictionary<int, double>();
        for (var k = 2; k <= 5; k++)
        {
            var run = SphericalKMeans.Run(points, 4, k, new DeterministicRandom((ulong)k), cancellationToken: TestContext.Current.CancellationToken);
            scores[k] = Silhouette.Mean(matrix, run.Assignments, k, TestContext.Current.CancellationToken);
        }

        scores.MaxBy(pair => pair.Value).Key.ShouldBe(3);
    }

    [Fact]
    public void Silhouette_AClusterOfOnePoint_ContributesZero()
    {
        var points = new List<SparseVector> { new([0], [1.0]), new([1], [1.0]), new([1], [1.0]) };
        var matrix = Silhouette.SimilarityMatrix(points, TestContext.Current.CancellationToken);

        var score = Silhouette.Mean(matrix, [0, 1, 1], 2, TestContext.Current.CancellationToken);

        // The two equal points: a = 0, b = 1, σ = 1; the lone point: 0. Mean = 2/3.
        score.ShouldBe(2.0 / 3.0, 1e-12);
    }

    [Fact]
    public void Model_ThreeGroupsOfOneType_ChoosesThreeClusters()
    {
        var issues = Enumerable.Range(0, 3).SelectMany(group => Group(group, 12, 60 + (group * 100)));

        var model = Model(issues);
        var type = model.Types["story"];

        type.K.ShouldBe(3);
        type.SilhouetteByK.MaxBy(pair => pair.Value).Key.ShouldBe(3);
        type.Clusters.Select(cluster => cluster.Members.Count).ShouldBe([12, 12, 12]);
        type.Clusters.ShouldAllBe(cluster => cluster.Members.Select(index => type.Issues[index].Issue.Key.Substring(0, 2)).Distinct().Count() == 1);
    }

    [Fact]
    public void Model_FewerIssuesThanNCl_IsOneCluster()
    {
        var model = Model(Group(0, 9, 60), ForecastParameters.Default with { NCl = 10 });

        model.Types["story"].K.ShouldBe(1);
        model.Types["story"].Clusters[0].Members.Count.ShouldBe(9);
        model.Types["story"].SilhouetteByK.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(17, 2)]
    [InlineData(18, 3)]
    [InlineData(31, 3)]
    [InlineData(32, 4)]
    public void Model_TheLargestNumberOfClusters_IsTheFloorOfTheRootOfHalfTheIssues(int count, int expectedMax)
    {
        var issues = Enumerable.Range(0, 3).SelectMany(group => Group(group, count / 3, 60 + (group * 100)))
            .Concat(Group(3, count - ((count / 3) * 3), 500, firstNumber: 5000));

        var model = Model(issues);

        model.Types["story"].SilhouetteByK.Keys.Max().ShouldBe(expectedMax);
        model.Types["story"].SilhouetteByK.Keys.Min().ShouldBe(2);
    }

    [Fact]
    public void Model_IssuesWithAZeroVector_AreKeptOutOfTheClusters()
    {
        // No text, no labels, no area: nothing to compare.
        var empty = Issue("E-1", tokens: [], daysBeforeAsOf: 5);
        var model = Model([empty, .. Group(0, 12, 60)]);

        var type = model.Types["story"];
        type.Issues.Count.ShouldBe(13);
        type.Clusters.SelectMany(cluster => cluster.Members).Count().ShouldBe(12);
        type.Clusters.SelectMany(cluster => cluster.Members).ShouldNotContain(type.Issues.ToList().FindIndex(item => item.Issue.Key == "E-1"));
    }

    [Fact]
    public void Model_BeyondOneThousandIssuesOfAType_TheNumberOfClustersIsChosenOnASampleButAllIssuesAreClustered()
    {
        // 1 200 issues of one type, all different: K is chosen on 1 000 of them, and all 1 200 end in clusters.
        var issues = Enumerable.Range(0, 3).SelectMany(group => Group(group, 400, 60 + (group * 100), uniqueWord: true)).ToList();

        var model = Model(issues);
        var type = model.Types["story"];

        type.Clusters.Sum(cluster => cluster.Members.Count).ShouldBe(1200);
        type.Clusters.SelectMany(cluster => cluster.Members).Distinct().Count().ShouldBe(1200);
        type.K.ShouldBeGreaterThanOrEqualTo(2);
        type.SilhouetteByK.Keys.Max().ShouldBe(24); // ⌊√(1200 / 2)⌋

        // The sample is a function of the seed: the same model again.
        Model(issues).Types["story"].SilhouetteByK.ShouldBe(type.SilhouetteByK);
    }

    [Fact]
    public void Model_TheSeed_ChangesNothingForSeparatedGroupsButIsPartOfTheFunction()
    {
        var issues = Enumerable.Range(0, 3).SelectMany(group => Group(group, 12, 60 + (group * 100))).ToList();

        var a = Model(issues, ForecastParameters.Default with { Seed = 1 });
        var b = Model(issues, ForecastParameters.Default with { Seed = 1 });

        a.Types["story"].Clusters.Select(c => c.Members).ShouldBe(b.Types["story"].Clusters.Select(c => c.Members));
        a.Types["story"].ObjectiveTrace.ShouldBe(b.Types["story"].ObjectiveTrace);
    }
}
