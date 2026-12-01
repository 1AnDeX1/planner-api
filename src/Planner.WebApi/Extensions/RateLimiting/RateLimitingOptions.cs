namespace Planner.WebApi.Extensions.RateLimiting;

/// <summary>Configuration section <c>RateLimiting</c>: fixed windows per client, no queue. <c>Enabled=false</c> switches every limit off (tests).</summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public bool Enabled { get; set; } = true;

    /// <summary><c>register</c>, <c>login</c>, <c>refresh</c>: per minute, by client address.</summary>
    public int AuthPerMinute { get; set; } = 10;

    /// <summary>Forecasts, the backlog, issue search, tracker person search, linking: per minute, by user.</summary>
    public int ForecastPerMinute { get; set; } = 30;

    /// <summary><c>startSync</c>: per minute, by user.</summary>
    public int SyncPerMinute { get; set; } = 5;

    /// <summary><c>addMember</c> (guessing of e-mail addresses): per hour, by user.</summary>
    public int AdminPerHour { get; set; } = 30;

    /// <summary><c>previewSprintPlan</c> ("what if" of the planning page, one call per change of the list): per minute, by user.</summary>
    public int SprintPreviewPerMinute { get; set; } = 120;

    /// <summary>Everything else except the health probes and the OpenAPI file: per minute, by user or address.</summary>
    public int DefaultPerMinute { get; set; } = 600;
}
