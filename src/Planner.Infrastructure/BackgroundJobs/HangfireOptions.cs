namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>Configuration section <c>Hangfire</c>. The dashboard is never published.</summary>
public sealed class HangfireOptions
{
    public const string SectionName = "Hangfire";

    /// <summary>Whether this process executes background jobs. Switch it off for a process that only serves requests.</summary>
    public bool ServerEnabled { get; set; } = true;

    public int WorkerCount { get; set; } = 2;
}
