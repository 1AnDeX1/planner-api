using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using static Planner.Domain.UnitTests.Forecasting.ForecastBuilders;

namespace Planner.Domain.UnitTests.Forecasting;

[Trait("UC", "UC-02")]
public class ClusterEngineTests
{
    private static readonly int[] NineTimes = [45, 60, 75, 90, 90, 120, 150, 180, 360];

    private static string[] Words(int group) => [$"g{group}w0", $"g{group}w1", $"g{group}w3", "common"];

    /// <summary>One group of issues whose times are given: they all share the text, so there is a single cluster.</summary>
    private static List<HistoricalIssue> OneCluster(IEnumerable<int> times, string type = "story")
        => [.. times.Select((minutes, i) => Issue($"K-{i:000}", type, tokens: Words(0), daysBeforeAsOf: 1 + i, minutes: minutes))];

    private static ForecastRequest ForGroupZero(int? estimate = null, IEnumerable<Guid>? excluded = null, IEnumerable<Guid>? forced = null)
        => Request("story", tokens: Words(0), estimate: estimate, excluded: excluded, forced: forced);

    [Fact]
    public void Run_NineTimes_GivesThePercentilesTheRiskAndTheTrust()
    {
        var result = Run(ForGroupZero(estimate: 120), OneCluster(NineTimes));

        result.Status.ShouldBe(ForecastStatus.Ok);
        result.P15Minutes.ShouldBe(63);
        result.P50Minutes.ShouldBe(90);
        result.P85Minutes.ShouldBe(174);
        ((double)result.P85Minutes!.Value / result.P15Minutes!.Value).ShouldBe(2.76, 0.01);
        result.AnalogCount.ShouldBe(9);
        result.Confidence.ShouldBe(Confidence.Medium);
        result.Risk!.ExceedProbability.ShouldBe(3.0 / 9.0, 1e-12);
        result.Source.ShouldBe(ForecastSource.Cluster);
        result.Engine.ShouldBe("cluster");
        result.ModelVersion.ShouldBe("cluster-1.0");
        result.NominalCoverage.ShouldBe(0.70);
    }

    [Fact]
    public void Run_TheRiskIsTheShareOfTimesStrictlyAboveTheEstimate()
    {
        Run(ForGroupZero(estimate: 60), OneCluster(NineTimes)).Risk!.ExceedProbability.ShouldBe(7.0 / 9.0, 1e-12);

        // A tie is not an overrun: 90 appears twice, and only the times above it count.
        Run(ForGroupZero(estimate: 90), OneCluster(NineTimes)).Risk!.ExceedProbability.ShouldBe(4.0 / 9.0, 1e-12);

        Run(ForGroupZero(), OneCluster(NineTimes)).Risk.ShouldBeNull();
    }

    [Theory]
    [InlineData(0.29, RiskLevel.Low)]
    [InlineData(0.30, RiskLevel.Medium)]
    [InlineData(0.59, RiskLevel.Medium)]
    [InlineData(0.60, RiskLevel.High)]
    public void Run_TheRiskLevelsStartAtTheirThresholds(double wanted, RiskLevel expected)
    {
        // 100 times 1..100 minutes: an estimate of 100 − share·100 is exceeded by exactly that share of them.
        var issues = OneCluster(Enumerable.Range(1, 100).Select(x => x + 100));
        var estimate = 200 - (int)Math.Round(wanted * 100);

        var result = Run(ForGroupZero(estimate: estimate), issues);

        result.Risk!.ExceedProbability.ShouldBe(wanted, 1e-12);
        result.Risk.Level.ShouldBe(expected);
    }

    /// <summary>
    /// <paramref name="n"/> times whose P15 is exactly <paramref name="low"/> and P85 exactly <paramref name="high"/>: the order statistics
    /// either side of both percentiles are set to those values.
    /// </summary>
    private static int[] Times(int n, int low, int high)
    {
        // The positions h = (n − 1)·q + 1: the high value sits at ⌊h85⌋ and above, so both order statistics around P85 are high;
        // everything below is low, so both around P15 are low.
        var firstHigh = (int)Math.Floor(((n - 1) * 0.85) + 1.0);
        return [.. Enumerable.Range(1, n).Select(position => position >= firstHigh ? high : low)];
    }

    [Theory]
    [InlineData(15, 300, Confidence.High)]
    [InlineData(14, 300, Confidence.Medium)]
    [InlineData(15, 301, Confidence.Medium)]
    [InlineData(8, 500, Confidence.Medium)]
    [InlineData(8, 501, Confidence.Low)]
    [InlineData(7, 200, Confidence.Low)]
    public void Run_TrustFollowsTheCountAndTheRatioWithTheirBoundariesIncluded(int n, int high, Confidence expected)
    {
        var result = Run(ForGroupZero(), OneCluster(Times(n, 100, high)), ForecastParameters.Default with { WMax = 1000 });

        result.Status.ShouldBe(ForecastStatus.Ok);
        result.P15Minutes.ShouldBe(100);
        result.P85Minutes.ShouldBe(high);
        result.Confidence.ShouldBe(expected, $"n = {n}, ratio = {high / 100.0}");
    }

    [Fact]
    public void Run_NoIssueOfTheType_AbstainsWithNoHistory()
    {
        var result = Run(Request("bug", tokens: Words(0)), OneCluster(NineTimes));

        result.Status.ShouldBe(ForecastStatus.Abstained);
        result.AbstainReason.ShouldBe(AbstainReason.NoHistory);
        result.P50Minutes.ShouldBeNull();
        result.Cluster.ShouldBeNull();
        result.Analogs.ShouldBeEmpty();
    }

    [Fact]
    public void Run_EmptyHistory_AbstainsWithNoHistory()
        => Run(ForGroupZero(), []).AbstainReason.ShouldBe(AbstainReason.NoHistory);

    [Fact]
    public void Run_TheTypeMustMatchLiterally()
        => Run(Request("Story", tokens: Words(0)), OneCluster(NineTimes)).AbstainReason.ShouldBe(AbstainReason.NoHistory);

    [Fact]
    public void Run_AnIssueWithNothingToCompare_AbstainsWithNoSimilar()
    {
        var result = Run(Request("story", tokens: ["never", "seen", "words"]), OneCluster(NineTimes));

        result.AbstainReason.ShouldBe(AbstainReason.NoSimilar);
    }

    [Fact]
    public void Run_SMin_IsAnInclusiveBoundary()
    {
        // The request shares one word of the four with a cluster of identical issues: the cosine is exactly 1/2 (the unknown words are dropped).
        var request = Request("story", tokens: ["g0w0", "x1", "x2", "x3"]);
        var issues = OneCluster(NineTimes);

        Run(request, issues, ForecastParameters.Default with { SMin = 0.5 }).Status.ShouldBe(ForecastStatus.Ok);

        var refused = Run(request, issues, ForecastParameters.Default with { SMin = 0.5000001 });
        refused.Status.ShouldBe(ForecastStatus.Abstained);
        refused.AbstainReason.ShouldBe(AbstainReason.NoSimilar);
        refused.AnalogCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(4, false)]
    public void Run_NMin_IsAnInclusiveBoundary(int count, bool forecast)
    {
        var result = Run(ForGroupZero(), OneCluster(Enumerable.Repeat(100, count)), ForecastParameters.Default with { NMin = 5 });

        result.Status.ShouldBe(forecast ? ForecastStatus.Ok : ForecastStatus.Abstained);
        if (!forecast)
        {
            result.AbstainReason.ShouldBe(AbstainReason.TooFewIssues);
            result.AnalogCount.ShouldBe(count);
            result.Nearest.Count.ShouldBe(count);
        }
    }

    [Fact]
    public void Run_TooFewIssues_ShowsAtMostFiveNearestOfTheType()
    {
        var issues = OneCluster(Enumerable.Repeat(100, 4)).Concat(OneCluster([10, 20, 30, 40, 50, 60, 70], "story").Select((x, i) => x with { Key = $"Z-{i}", Id = Guid.NewGuid(), Tokens = ["q1", "q2"] })).ToList();

        var result = Run(ForGroupZero(), issues, ForecastParameters.Default with { NMin = 20 });

        result.AbstainReason.ShouldBe(AbstainReason.TooFewIssues);
        result.Nearest.Count.ShouldBe(5);
        result.Nearest.Select(n => n.Rank).ShouldBe([1, 2, 3, 4, 5]);
        result.Nearest.Select(n => n.Similarity).ShouldBe(result.Nearest.Select(n => n.Similarity).OrderDescending());
    }

    [Theory]
    [InlineData(100, 1000, true)]
    [InlineData(100, 1001, false)]
    public void Run_WMax_IsAnExclusiveBoundaryOfTheRatio(int low, int high, bool forecast)
    {
        // Eight issues at the low time, and enough at the high one that P85 = high while P15 stays low.
        var times = Enumerable.Repeat(low, 8).Concat(Enumerable.Repeat(high, 7)).ToArray();

        var result = Run(ForGroupZero(), OneCluster(times), ForecastParameters.Default with { WMax = 10 });

        result.P85Minutes.ShouldBe(forecast ? (int?)high : null);
        result.Status.ShouldBe(forecast ? ForecastStatus.Ok : ForecastStatus.Abstained);
        if (!forecast)
        {
            result.AbstainReason.ShouldBe(AbstainReason.SpreadTooLarge);
            result.Nearest.Count.ShouldBe(5);
            result.AnalogCount.ShouldBe(15);
        }
    }

    [Fact]
    public void Run_PercentilesNeverDecrease_AndAreAtLeastOneMinute()
    {
        var result = Run(ForGroupZero(), OneCluster(Enumerable.Repeat(1, 6)));

        result.P15Minutes.ShouldBe(1);
        (result.P15Minutes <= result.P50Minutes && result.P50Minutes <= result.P85Minutes).ShouldBeTrue();
    }

    [Fact]
    public void Run_TheBorderRule_MergesTwoClustersWhenTheRequestIsBetweenThem()
    {
        // Two groups of different words; the request has half the words of each, so the two cosines are equal.
        var issues = Group(0, 12, 60).Concat(Group(1, 12, 300)).ToList();
        var request = Request("story", tokens: ["g0w0", "g0w1", "g1w0", "g1w1"]);

        var merged = Run(request, issues);
        merged.Status.ShouldBe(ForecastStatus.Ok);
        merged.Cluster!.Merged.ShouldBeTrue();
        merged.Cluster.Size.ShouldBe(24);
        merged.AnalogCount.ShouldBe(24);

        var apart = Run(request, issues, ForecastParameters.Default with { EpsBorder = 0.0 });
        apart.Cluster!.Merged.ShouldBeFalse();
        apart.Cluster.Size.ShouldBe(12);
    }

    [Fact]
    public void Run_AClearlyNearestCluster_IsNotMerged()
    {
        var issues = Group(0, 12, 60).Concat(Group(1, 12, 300)).ToList();
        var request = Request("story", tokens: ["g0w0", "g0w1", "g0w3"]);

        var result = Run(request, issues);

        result.Cluster!.Merged.ShouldBeFalse();
        result.Cluster.Size.ShouldBe(12);
        result.P50Minutes!.Value.ShouldBeLessThan(100);
    }

    [Fact]
    public void Run_TheDifferentTypeNeverEntersTheAnalogs()
    {
        var other = Group(0, 12, 5000, type: "bug", firstNumber: 100);
        var issues = OneCluster(NineTimes).Concat(other).ToList();

        var result = Run(ForGroupZero(), issues);

        var bugIds = issues.Where(i => i.IssueType == "bug").Select(i => i.Id).ToHashSet();
        result.Analogs.Select(a => a.IssueId).ShouldAllBe(id => !bugIds.Contains(id));
        result.P85Minutes.ShouldBe(174);
    }

    [Fact]
    public void Run_AnIssueOfAnotherTypeAddedByHand_IsIgnored()
    {
        var bug = Issue("B-1", "bug", tokens: Words(0), minutes: 9999);
        var result = Run(ForGroupZero(forced: [bug.Id]), [.. OneCluster(NineTimes), bug]);

        result.AnalogCount.ShouldBe(9);
        result.Analogs.ShouldAllBe(a => a.IssueId != bug.Id);
    }

    [Fact]
    public void Run_AnIssueCompletedAtOrAfterTheMoment_DoesNotChangeAnything()
    {
        var past = OneCluster(NineTimes);
        var future = new[]
        {
            Issue("F-1", tokens: ["completely", "other", "words", "g0w0"], daysBeforeAsOf: 0, minutes: 5000),
            Issue("F-2", tokens: ["g0w0", "g0w1"], daysBeforeAsOf: -3, minutes: 7000),
        };

        var without = Run(ForGroupZero(estimate: 100), past);
        var with = Run(ForGroupZero(estimate: 100), [.. past, .. future]);

        Fingerprint(with).ShouldBe(Fingerprint(without));
    }

    [Fact]
    public void Build_AnIssueCompletedAfterTheMoment_IsNotInTheModelAtAll()
    {
        var past = OneCluster(NineTimes);
        var future = Issue("F-1", tokens: ["brandnewword"], daysBeforeAsOf: -1, minutes: 5000);

        var model = Model([.. past, future]);

        model.UsableCount.ShouldBe(9);
        model.Types["story"].Issues.ShouldAllBe(item => item.Issue.Key != "F-1");
        model.NewestCompletedAt.ShouldBe(past.Max(i => i.CompletedAt));
    }

    [Fact]
    public void Run_AModelBuiltForALaterMoment_IsRefused()
    {
        var model = Model(OneCluster(NineTimes), asOf: AsOf.AddDays(5));

        Should.Throw<ArgumentException>(() => new ClusterForecastEngine().Run(ForGroupZero(), model, ForecastParameters.Default));
    }

    [Trait("Req", "FR-17")]
    [Fact]
    public void Run_ExcludingAnalogs_ChangesThePercentilesAndTheRisk()
    {
        var issues = OneCluster(NineTimes);
        var big = issues.Where(i => i.TargetMinutes >= 150).Select(i => i.Id).ToArray();

        var result = Run(ForGroupZero(estimate: 120, excluded: big), issues, ForecastParameters.Default with { NMin = 5 });

        result.AnalogCount.ShouldBe(6);
        result.P85Minutes!.Value.ShouldBeLessThan(174);
        result.Risk!.ExceedProbability.ShouldBe(0.0);
        result.Analogs.Where(a => a.Excluded).Select(a => a.IssueId).Order().ShouldBe(big.Order());
    }

    [Trait("Req", "FR-17")]
    [Fact]
    public void Run_ExcludingTheWholeCluster_AbstainsWithTooFewIssues()
    {
        var issues = OneCluster(NineTimes);

        var result = Run(ForGroupZero(excluded: issues.Select(i => i.Id)), issues);

        result.AbstainReason.ShouldBe(AbstainReason.TooFewIssues);
        result.AnalogCount.ShouldBe(0);
    }

    [Trait("Req", "FR-17")]
    [Fact]
    public void Run_AddingAnIssueByHand_PutsItAmongTheAnalogs()
    {
        var group = Group(0, 12, 60).ToList();
        var elsewhere = Group(1, 12, 300).ToList();
        var issues = group.Concat(elsewhere).ToList();
        var request = Request("story", tokens: ["g0w0", "g0w1", "g0w3"]);

        var before = Run(request, issues);
        var after = Run(request with { Forced = new HashSet<Guid> { elsewhere[0].Id } }, issues);

        after.AnalogCount.ShouldBe(before.AnalogCount + 1);
        after.Analogs.Single(a => a.IssueId == elsewhere[0].Id).AddedManually.ShouldBeTrue();
        before.Analogs.ShouldAllBe(a => !a.AddedManually);
    }

    [Trait("Req", "FR-16")]
    [Fact]
    public void Run_TheAnalogsShownAreTheClosestFirst_WithTheirBlockCosines()
    {
        var issues = Group(0, 9, 60, labels: ["a"], components: [@"P\B\A"]).ToList();
        var request = Request("story", components: [@"P\B\A"], labels: ["a"], tokens: Words(0));

        var result = Run(request, issues, ForecastParameters.Default with { AnalogsShown = 4 });

        result.Analogs.Count.ShouldBe(4);
        result.Analogs.Select(a => a.Rank).ShouldBe([1, 2, 3, 4]);
        result.Analogs.Select(a => a.Similarity).ShouldBe(result.Analogs.Select(a => a.Similarity).OrderDescending());
        result.Analogs[0].WhySimilar.Labels.ShouldBe(1.0, 1e-9);
        result.Analogs[0].WhySimilar.Area.ShouldBe(1.0, 1e-9);
        result.Analogs[0].WhySimilar.Text.ShouldBeInRange(0.0, 1.0);
    }

    [Fact]
    public void Run_EqualSimilarity_IsOrderedByTheNewestThenByKey()
    {
        var a = Issue("K-B", tokens: Words(0), daysBeforeAsOf: 5);
        var b = Issue("K-A", tokens: Words(0), daysBeforeAsOf: 5);
        var c = Issue("K-C", tokens: Words(0), daysBeforeAsOf: 2);
        var rest = Enumerable.Range(0, 4).Select(i => Issue($"R-{i}", tokens: Words(0), daysBeforeAsOf: 20 + i));

        var result = Run(ForGroupZero(), [a, b, c, .. rest]);

        var keysById = new[] { a, b, c }.ToDictionary(i => i.Id, i => i.Key);
        result.Analogs.Take(3).Select(x => keysById[x.IssueId]).ShouldBe(["K-C", "K-A", "K-B"]);
    }

    [Trait("Req", "NFR-04")]
    [Fact]
    public void Run_TheOrderOfTheSnapshot_DoesNotMatter()
    {
        var issues = Enumerable.Range(0, 3).SelectMany(group => Group(group, 12, 60 + (group * 100))).ToList();
        var request = Request("story", tokens: ["g1w0", "g1w1", "g0w3"], estimate: 200);
        var expected = Fingerprint(Run(request, issues));

        var random = new Random(5);
        for (var round = 0; round < 5; round++)
        {
            var shuffled = issues.OrderBy(_ => random.Next()).ToList();
            Fingerprint(Run(request, shuffled)).ShouldBe(expected);
        }
    }

    [Trait("Req", "NFR-04")]
    [Fact]
    public void Run_TheSameInput_GivesTheSameResultBitForBit()
    {
        var issues = Enumerable.Range(0, 3).SelectMany(group => Group(group, 12, 60 + (group * 100))).ToList();
        var request = Request("story", tokens: ["g2w0", "g2w1"], estimate: 250);

        Fingerprint(Run(request, issues)).ShouldBe(Fingerprint(Run(request, issues)));
    }

    [Fact]
    public void Run_ConceptsMode_ComparesByConceptsAndRefusesToMixTheSpaces()
    {
        var issues = Enumerable.Range(0, 9)
            .Select(i => Issue($"C-{i}", tokens: ["ignored"], concepts: ["payment", "refund"], minutes: 100 + i, daysBeforeAsOf: 1 + i))
            .ToList();

        var ok = Run(Request("story", tokens: ["whatever"], concepts: ["payment"]), issues, mode: TextMode.Claude);
        ok.Status.ShouldBe(ForecastStatus.Ok);
        ok.TextModeUsed.ShouldBe(TextMode.Claude);
        ok.Concepts.ShouldBe(["payment"]);

        // Words in a model of concepts, and the other way round, are mistakes of the caller, not a forecast.
        Should.Throw<InvalidOperationException>(() => Run(Request("story", tokens: ["x"]), issues, mode: TextMode.Claude));
        Should.Throw<InvalidOperationException>(() => Run(Request("story", tokens: ["x"], concepts: ["payment"]), issues, mode: TextMode.Words));
    }

    [Fact]
    public void Build_ConceptsMode_FallsBackToWordsBelowNinetyFivePercent()
    {
        List<HistoricalIssue> Make(int withConcepts) => [.. Enumerable.Range(0, 20).Select(i => Issue(
            $"C-{i}",
            tokens: Words(0),
            concepts: i < withConcepts ? ["payment"] : null,
            daysBeforeAsOf: 1 + i))];

        var full = Model(Make(20), mode: TextMode.Claude);
        full.TextModeUsed.ShouldBe(TextMode.Claude);
        full.FallbackReason.ShouldBeNull();

        var enough = Model(Make(19), mode: TextMode.Claude); // exactly 95 %
        enough.TextModeUsed.ShouldBe(TextMode.Claude);

        var lacking = Model(Make(18), mode: TextMode.Claude); // 90 %
        lacking.TextModeUsed.ShouldBe(TextMode.Words);
        lacking.FallbackReason.ShouldBe(TextFallbackReason.IndexIncomplete);
    }
}
