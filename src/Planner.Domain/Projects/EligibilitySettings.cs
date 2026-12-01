using Planner.Domain.Common;

namespace Planner.Domain.Projects;

/// <summary>Rules deciding whether a completed issue may serve as an analog. Fixed when the project is created.</summary>
public sealed class EligibilitySettings : ValueObject
{
    private EligibilitySettings(int minTargetMinutes, string[] excludedResolutions)
    {
        MinTargetMinutes = minTargetMinutes;
        ExcludedResolutions = excludedResolutions;
    }

    /// <summary>
    /// 10 minutes of target time; Won't Fix, Duplicate, Cannot Reproduce and Won't Do (what Jira Cloud calls the first one) are excluded.
    /// </summary>
    public static EligibilitySettings Default { get; } = Create(10, ["Won't Fix", "Duplicate", "Cannot Reproduce", "Won't Do"]);

    public int MinTargetMinutes { get; }

    public IReadOnlyList<string> ExcludedResolutions { get; }

    public static EligibilitySettings Create(int minTargetMinutes, IEnumerable<string>? excludedResolutions)
    {
        Guard.Against(minTargetMinutes < 0, $"'{nameof(minTargetMinutes)}' must not be negative.");

        var resolutions = (excludedResolutions ?? [])
            .Select(resolution => Guard.NotEmpty(resolution).Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new EligibilitySettings(minTargetMinutes, resolutions);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return MinTargetMinutes;
        yield return ExcludedResolutions.Count;
        foreach (var resolution in ExcludedResolutions)
        {
            yield return resolution;
        }
    }
}
