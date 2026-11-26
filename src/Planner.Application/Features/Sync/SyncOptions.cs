namespace Planner.Application.Features.Sync;

/// <summary>Configuration section <c>Sync</c> (plans/00-architecture.md, section 5).</summary>
public sealed class SyncOptions
{
    public const string SectionName = "Sync";

    public bool IncrementalEnabled { get; set; }

    public string IncrementalCron { get; set; } = "*/15 * * * *";

    /// <summary>Issues fetched and saved in one step; one step is one transaction.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>A run that has been running longer than this is presumed dead and is failed with the code <c>stale</c>.</summary>
    public int StaleRunMinutes { get; set; } = 120;

    /// <summary>Days a finished run is kept (the 20 most recent runs of a project are kept whatever their age; plan 11).</summary>
    public int RunRetentionDays { get; set; } = 180;
}
