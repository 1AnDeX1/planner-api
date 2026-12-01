using System.Diagnostics;
using System.Globalization;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Forecasting;

/// <summary>A build of the cluster model can be abandoned, so that the application can stop while it builds one; the token changes no number.</summary>
public class ModelBuildCancellationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // One type, 8 themes of 50 words: the shape that is the slowest to build.
    private static HistorySnapshot History(int count)
    {
        var issues = new List<HistoricalIssue>(count);
        for (var g = 1; g <= count; g++)
        {
            var tokens = new string[25];
            for (var k = 0; k < tokens.Length; k++)
            {
                tokens[k] = "w" + (((g % 8) * 50) + (((g * 13) + (k * 7)) % 50)).ToString(CultureInfo.InvariantCulture);
            }

            issues.Add(new HistoricalIssue(
                new Guid(g, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]),
                "P-" + g.ToString(CultureInfo.InvariantCulture),
                "story",
                new HashSet<string>(StringComparer.Ordinal) { "label" + (g % 20).ToString(CultureInfo.InvariantCulture) },
                new HashSet<string>(StringComparer.Ordinal) { "component" + (g % 8).ToString(CultureInfo.InvariantCulture) },
                tokens,
                null,
                Now.AddMinutes(-g),
                30 + (g % 900),
                null,
                TargetSource.Worklog));
        }

        return new HistorySnapshot(Guid.NewGuid(), 1, issues);
    }

    [Fact]
    public void ACancelledToken_BuildsNothing()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Should.Throw<OperationCanceledException>(
            () => ClusterModelBuilder.Build(History(50), ForecastParameters.Default, Now, TextMode.Words, cancellationToken: cancelled.Token));
    }

    [Fact]
    public async Task ACancellationDuringTheBuild_EndsItQuickly()
    {
        var history = History(60_000);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var build = Task.Run(
            () => ClusterModelBuilder.Build(history, ForecastParameters.Default, Now, TextMode.Words, cancellationToken: cancellation.Token),
            Ct);

        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        build.IsCompleted.ShouldBeFalse("the history must be large enough for the build to be still running");
        var watch = Stopwatch.StartNew();
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => build.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void ATokenThatIsNotCancelled_GivesTheSameModel()
    {
        var history = History(3_000);
        using var live = new CancellationTokenSource();

        var without = ClusterModelBuilder.Build(history, ForecastParameters.Default, Now, TextMode.Words, cancellationToken: CancellationToken.None);
        var with = ClusterModelBuilder.Build(history, ForecastParameters.Default, Now, TextMode.Words, cancellationToken: live.Token);

        var (a, b) = (without.Types["story"], with.Types["story"]);
        b.K.ShouldBe(a.K);
        b.SilhouetteByK.ShouldBe(a.SilhouetteByK);
        b.ObjectiveTrace.ShouldBe(a.ObjectiveTrace);
        for (var c = 0; c < a.K; c++)
        {
            b.Clusters[c].Members.ShouldBe(a.Clusters[c].Members);
            b.Clusters[c].Center.Values.ToArray().ShouldBe(a.Clusters[c].Center.Values.ToArray());
        }
    }
}
