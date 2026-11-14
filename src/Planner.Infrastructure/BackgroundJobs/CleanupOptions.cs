namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>Configuration section <c>Cleanup</c>: how long spent data is kept before the recurring cleanup jobs remove it.</summary>
public sealed class CleanupOptions
{
    public const string SectionName = "Cleanup";

    /// <summary>
    /// Days a refresh token is kept after it expired or was revoked. The reuse detection of plan 02 looks back seconds (the grace window),
    /// so a week keeps every chain that matters with a wide margin.
    /// </summary>
    public int RefreshTokenRetentionDays { get; set; } = 7;
}
