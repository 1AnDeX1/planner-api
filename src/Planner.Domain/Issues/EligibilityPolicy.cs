using Planner.Domain.Projects;

namespace Planner.Domain.Issues;

/// <summary>Decides whether a completed issue may serve as an analog. The first violated condition is the reason.</summary>
public static class EligibilityPolicy
{
    public static (bool IsEligible, IneligibleReason? Reason) Evaluate(IssueFacts facts, EligibilitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(settings);

        if (!facts.IsDone)
        {
            return (false, IneligibleReason.NotCompleted);
        }

        if (facts.CompletedAt is null)
        {
            return (false, IneligibleReason.NoCompletedAt);
        }

        if (facts.TargetMinutes is null)
        {
            return (false, IneligibleReason.NoTarget);
        }

        if (facts.TargetMinutes < settings.MinTargetMinutes)
        {
            return (false, IneligibleReason.BelowMinThreshold);
        }

        if (IsExcluded(facts.Resolution, settings))
        {
            return (false, IneligibleReason.ExcludedResolution);
        }

        if (facts.SnapshotQuality == SnapshotQuality.Inconsistent)
        {
            return (false, IneligibleReason.SnapshotInconsistent);
        }

        return (true, null);
    }

    private static bool IsExcluded(string? resolution, EligibilitySettings settings)
    {
        var value = resolution?.Trim();
        return !string.IsNullOrEmpty(value)
            && settings.ExcludedResolutions.Any(excluded => string.Equals(Comparable(excluded), Comparable(value), StringComparison.OrdinalIgnoreCase));
    }

    // Trackers and their users write "Won't" with the typewriter apostrophe or with the typographic one (U+2019): both mean the same.
    private static string Comparable(string resolution) => resolution.Replace('’', '\'');
}
