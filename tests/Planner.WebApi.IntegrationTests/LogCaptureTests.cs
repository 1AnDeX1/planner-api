using Serilog;
using Serilog.Events;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests;

/// <summary>The log checks of the other tests are only worth something if they can fail, and say why.</summary>
public class LogCaptureTests
{
    private static (ILogger Logger, CapturingLogSink Sink) NewLogger()
    {
        var sink = new CapturingLogSink();
        return (new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger(), sink);
    }

    [Fact]
    public void Sinks_OfSeparateLoggers_DoNotSeeEachOthersEvents()
    {
        var (first, firstSink) = NewLogger();
        var (second, secondSink) = NewLogger();

        first.Information("only for the first {Id}", Guid.NewGuid());
        second.Information("only for the second");

        firstSink.EventsSince(0).Select(e => e.Template).ShouldBe(["only for the first {Id}"]);
        secondSink.EventsSince(0).Select(e => e.Template).ShouldBe(["only for the second"]);
    }

    [Fact]
    public void EventsSince_ReturnsOnlyEventsAfterTheMark()
    {
        var (logger, sink) = NewLogger();
        logger.Information("before");
        var mark = sink.Mark();
        logger.Warning("after");

        sink.EventsSince(mark).Select(e => (e.Level, e.Template)).ShouldBe([(LogEventLevel.Warning, "after")]);
    }

    [Fact]
    public void ShouldNotContainSecrets_ALeak_IsReportedWithTheSecretLabelLevelAndTemplateButNotTheValue()
    {
        var (logger, sink) = NewLogger();
        logger.Error("Calling the tracker with {Auth}", "Bearer s3cr3t-value");

        var failure = Should.Throw<ShouldAssertException>(
            () => sink.EventsSince(0).ShouldNotContainSecrets(("tracker token", "s3cr3t-value"), ("other", "not-there")));

        failure.Message.ShouldContain("tracker token");
        failure.Message.ShouldContain("Error");
        failure.Message.ShouldContain("Calling the tracker with {Auth}");
        failure.Message.ShouldNotContain("other");
        failure.Message.ShouldNotContain("not-there");
    }

    [Fact]
    public void ShouldNotContainSecrets_NoEvents_Fails()
        => Should.Throw<ShouldAssertException>(() => new List<CapturedLogEvent>().ShouldNotContainSecrets(("x", "y")));

    [Fact]
    public void ShouldNotContainSecrets_EmptySecret_Fails()
    {
        var (logger, sink) = NewLogger();
        logger.Information("something");

        Should.Throw<ShouldAssertException>(() => sink.EventsSince(0).ShouldNotContainSecrets(("empty", "")));
    }

    [Fact]
    public void ShouldNotContainSecrets_CleanLog_Passes()
    {
        var (logger, sink) = NewLogger();
        logger.Information("Handled {Handler} for {UserId}", "RegisterCommand", Guid.NewGuid());

        sink.EventsSince(0).ShouldNotContainSecrets(("password", "hunter2"));
    }
}
