using System.Globalization;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Planner.WebApi.Logging;

namespace Planner.WebApi.IntegrationTests;

public class SensitiveDataMaskingTests
{
    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private static (Serilog.ILogger Logger, CollectingSink Sink) CreateLogger()
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration()
            .Enrich.With<SensitiveDataMaskingEnricher>()
            .WriteTo.Sink(sink)
            .CreateLogger();
        return (logger, sink);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("Password")]
    [InlineData("token")]
    [InlineData("secret")]
    [InlineData("authorization")]
    [InlineData("refreshToken")]
    [InlineData("apiToken")]
    public void SensitiveNames_AreRecognized(string name)
        => SensitiveDataMaskingEnricher.IsSensitive(name).ShouldBeTrue();

    [Theory]
    [InlineData("userName")]
    [InlineData("projectId")]
    [InlineData("correlationId")]
    public void OrdinaryNames_AreNotMasked(string name)
        => SensitiveDataMaskingEnricher.IsSensitive(name).ShouldBeFalse();

    [Fact]
    public void TopLevelProperties_AreMasked_OthersKept()
    {
        var (logger, sink) = CreateLogger();

        logger.Information("Login {UserName} {Password} {RefreshToken} {Authorization}", "bob", "p@ssw0rd", "rt-123", "Bearer abc");

        var rendered = sink.Events.Single().RenderMessage(CultureInfo.InvariantCulture);
        rendered.ShouldContain("bob");
        rendered.ShouldNotContain("p@ssw0rd");
        rendered.ShouldNotContain("rt-123");
        rendered.ShouldNotContain("Bearer abc");
        rendered.ShouldContain(SensitiveDataMaskingEnricher.Mask);
    }

    [Fact]
    public void DestructuredObjects_AreMaskedRecursively()
    {
        var (logger, sink) = CreateLogger();
        var request = new
        {
            UserName = "bob",
            Password = "p@ssw0rd",
            Nested = new { ApiToken = "tok-xyz", Count = 3 },
            Items = new[] { new { Secret = "s3cret", Name = "keep" } },
        };

        logger.Information("Handling {@Request}", request);

        var rendered = sink.Events.Single().RenderMessage(CultureInfo.InvariantCulture);
        rendered.ShouldContain("bob");
        rendered.ShouldContain("keep");
        rendered.ShouldNotContain("p@ssw0rd");
        rendered.ShouldNotContain("tok-xyz");
        rendered.ShouldNotContain("s3cret");
    }

    [Fact]
    public void DictionaryEntries_AreMaskedByKey()
    {
        var (logger, sink) = CreateLogger();
        var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer abc", ["Accept"] = "application/json" };

        logger.Information("Headers {@Headers}", headers);

        var rendered = sink.Events.Single().RenderMessage(CultureInfo.InvariantCulture);
        rendered.ShouldNotContain("Bearer abc");
        rendered.ShouldContain("application/json");
    }

    [Fact]
    public void LogContextProperties_AreMaskedToo()
    {
        var (logger, sink) = CreateLogger();

        logger.ForContext("apiToken", "ctx-token").Information("Calling tracker");

        sink.Events.Single().Properties["apiToken"].ToString().ShouldBe($"\"{SensitiveDataMaskingEnricher.Mask}\"");
    }
}
