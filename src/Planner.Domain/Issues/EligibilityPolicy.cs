using Planner.Domain.Projects;

namespace Planner.Domain.Issues;

/// <summary>Decides whether a completed issue may serve as an analog. The first violated condition is the reason.</summary>
public static class EligibilityPolicy
{
    public static (bool IsEligible, IneligibleReason? Reason) Evaluate(IssueFacts facts, EligibilitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(settings);

        if (facts.CompletedAt is null)
        {
            return (false, IneligibleReason.NotCompleted);
        }

        if (!facts.HasTimeline)
        {
            return (false, IneligibleReason.NoHistory);
        }

        if (facts.ActiveMinutes == 0)
        {
            return (false, IneligibleReason.NoInWorkTime);
        }

        if (facts.ActiveMinutes < settings.MinActiveMinutes)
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
            && settings.ExcludedResolutions.Any(excluded => string.Equals(excluded, value, StringComparison.OrdinalIgnoreCase));
    }
}
