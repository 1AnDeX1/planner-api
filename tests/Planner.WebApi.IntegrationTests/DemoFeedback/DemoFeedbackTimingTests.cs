using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests.DemoFeedback;

/// <summary>
/// Plan 12, criterion 7: how long the feedback seed takes. The seed measures itself (the last line of its log); this test starts the
/// application three times on copies of one database — the first start, a start that finds everything done, a start with the reset — and
/// writes the numbers to <c>%TEMP%/planner-demo-feedback-seed-timing.txt</c> (not asserted tightly: machines differ; only that the seed
/// stays far below the time a container is given before it is called unhealthy). The real stack of the author is not touched.
/// </summary>
[Collection(DemoFeedbackTestGroup.Name)]
public partial class DemoFeedbackTimingTests
{
    /// <summary>The HEALTHCHECK of the image: 15 s of grace, then five failed checks 15 s apart (docker/Dockerfile).</summary>
    private static readonly TimeSpan UnhealthyAfter = TimeSpan.FromSeconds(15 + (5 * 15));

    private readonly DemoFeedbackFixture _fixture;

    public DemoFeedbackTimingTests(DemoFeedbackFixture fixture)
    {
        _fixture = fixture;
    }

    [GeneratedRegex(@"Milliseconds=(\d+)")]
    private static partial Regex MillisecondsPattern();

    private static readonly IReadOnlyDictionary<string, string?> FeedbackOn = new Dictionary<string, string?> { ["Seed:DemoFeedback"] = "true" };

    private static readonly IReadOnlyDictionary<string, string?> FeedbackReset = new Dictionary<string, string?> { ["Seed:DemoFeedback"] = "true", ["Seed:DemoFeedbackReset"] = "true" };

    private static (TimeSpan Seed, TimeSpan Start) Measure(DemoFeedbackApiFactory factory)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        _ = factory.CreateClient();
        var start = started.Elapsed;

        var done = factory.Logs.EventsSince(0).Single(logged => logged.Template.StartsWith("Demo feedback seed done:", StringComparison.Ordinal));
        var milliseconds = long.Parse(MillisecondsPattern().Match(done.Rendered).Groups[1].Value, CultureInfo.InvariantCulture);
        return (TimeSpan.FromMilliseconds(milliseconds), start);
    }

    [DockerFact]
    public async Task TheSeed_TakesSecondsNotMinutes_OnTheFirstStartOnTheSecondAndWithTheReset()
    {
        var first = _fixture.Start(FeedbackOn);
        (TimeSpan Seed, TimeSpan Start) firstRun;
        string firstDatabase;
        try
        {
            firstRun = Measure(first);
        }
        finally
        {
            firstDatabase = await DemoFeedbackFixture.StopAsync(first);
        }

        var second = _fixture.Start(FeedbackOn, firstDatabase);
        (TimeSpan Seed, TimeSpan Start) secondRun;
        string secondDatabase;
        try
        {
            secondRun = Measure(second);
        }
        finally
        {
            secondDatabase = await DemoFeedbackFixture.StopAsync(second);
        }

        await using var third = _fixture.Start(FeedbackReset, secondDatabase);
        var thirdRun = Measure(third);

        var report = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"demo seed alone (new database, migrations, import of DEMO and SMALL, start of the host): {_fixture.ImportStart.TotalSeconds:0.0} s")
            .AppendLine(CultureInfo.InvariantCulture, $"feedback seed, first start:   {firstRun.Seed.TotalSeconds:0.0} s  (the start of the host with it, on a copy of the imported database: {firstRun.Start.TotalSeconds:0.0} s)")
            .AppendLine(CultureInfo.InvariantCulture, $"feedback seed, second start:  {secondRun.Seed.TotalSeconds:0.0} s  (host: {secondRun.Start.TotalSeconds:0.0} s)")
            .AppendLine(CultureInfo.InvariantCulture, $"feedback seed, with the reset: {thirdRun.Seed.TotalSeconds:0.0} s  (host: {thirdRun.Start.TotalSeconds:0.0} s)")
            .AppendLine(CultureInfo.InvariantCulture, $"a container is called unhealthy after about {UnhealthyAfter.TotalSeconds:0} s without an answer from /health/live")
            .ToString();
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "planner-demo-feedback-seed-timing.txt"), report, TestContext.Current.CancellationToken);

        // Far below the time the image allows before it is called unhealthy, with the import of the demo project on top of it.
        (firstRun.Seed + _fixture.ImportStart).ShouldBeLessThan(UnhealthyAfter, report);
        secondRun.Seed.ShouldBeLessThan(firstRun.Seed + TimeSpan.FromSeconds(5), "a start that finds everything done is not slower than the first one");
    }
}
