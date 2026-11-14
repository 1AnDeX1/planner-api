using System.Globalization;
using Serilog.Core;
using Serilog.Events;
using Shouldly;

namespace Planner.WebApi.IntegrationTests.TestSupport;

/// <summary>One captured log event: what happened (template, level) and everything that was rendered from it.</summary>
public sealed record CapturedLogEvent(LogEventLevel Level, string Template, string Rendered);

/// <summary>
/// Collects the log events of ONE application host (each factory has its own sink and, since the host logger is not the static
/// <c>Log.Logger</c>, receives only its own host's events). A test that checks the logs takes a <see cref="Mark"/> before it acts and
/// reads <see cref="EventsSince"/> afterwards, so that events of earlier tests in the same class are not its business.
/// </summary>
public sealed class CapturingLogSink : ILogEventSink
{
    private readonly object _gate = new();
    private readonly List<LogEvent> _events = [];

    public void Emit(LogEvent logEvent)
    {
        lock (_gate)
        {
            _events.Add(logEvent);
        }
    }

    /// <summary>The position after the last event captured so far.</summary>
    public int Mark()
    {
        lock (_gate)
        {
            return _events.Count;
        }
    }

    /// <summary>
    /// Events captured after <paramref name="mark"/>. Property values are rendered without a format string: a format such as
    /// "l" is valid for text but throws for other scalars (for example a Guid).
    /// </summary>
    public IReadOnlyList<CapturedLogEvent> EventsSince(int mark)
    {
        LogEvent[] snapshot;
        lock (_gate)
        {
            snapshot = [.. _events.Skip(mark)];
        }

        return [.. snapshot.Select(Capture)];
    }

    private static CapturedLogEvent Capture(LogEvent logEvent)
    {
        var properties = string.Join(" ", logEvent.Properties.Select(p => $"{p.Key}={p.Value.ToString(null, CultureInfo.InvariantCulture)}"));
        var rendered = $"{logEvent.RenderMessage(CultureInfo.InvariantCulture)} {properties} {logEvent.Exception}";
        return new CapturedLogEvent(logEvent.Level, logEvent.MessageTemplate.Text, rendered);
    }
}

public static class LogAssertions
{
    /// <summary>
    /// Fails when any event contains one of the secrets. The message names the secret (by label, never by value), the level and the
    /// template of each offending event, and how many events were examined; an empty capture is a failure of its own, because the
    /// check would prove nothing.
    /// </summary>
    public static void ShouldNotContainSecrets(this IReadOnlyList<CapturedLogEvent> events, params (string Label, string Secret)[] secrets)
    {
        events.Count.ShouldBeGreaterThan(0, "the test would prove nothing without log output of its own host");

        foreach (var (label, secret) in secrets)
        {
            secret.ShouldNotBeNullOrEmpty($"the secret '{label}' is empty, so searching for it proves nothing");
        }

        var offences = new List<string>();
        foreach (var captured in events)
        {
            foreach (var (label, secret) in secrets)
            {
                if (captured.Rendered.Contains(secret, StringComparison.Ordinal))
                {
                    offences.Add($"secret '{label}' appears in a {captured.Level} event with the template \"{captured.Template}\"");
                }
            }
        }

        offences.ShouldBeEmpty($"{offences.Count} offence(s) in {events.Count} captured event(s)");
    }
}
