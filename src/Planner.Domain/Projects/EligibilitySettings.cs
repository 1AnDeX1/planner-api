using Planner.Domain.Common;

namespace Planner.Domain.Projects;

/// <summary>Rules deciding whether a completed issue may serve as an analog. Fixed when the project is created.</summary>
public sealed class EligibilitySettings : ValueObject
{
    private EligibilitySettings(int minActiveMinutes, string[] excludedResolutions)
    {
        MinActiveMinutes = minActiveMinutes;
        ExcludedResolutions = excludedResolutions;
    }

    /// <summary>10 minutes; Won't Fix, Duplicate and Cannot Reproduce are excluded.</summary>
    public static EligibilitySettings Default { get; } = Create(10, ["Won't Fix", "Duplicate", "Cannot Reproduce"]);

    public int MinActiveMinutes { get; }

    public IReadOnlyList<string> ExcludedResolutions { get; }

    public static EligibilitySettings Create(int minActiveMinutes, IEnumerable<string>? excludedResolutions)
    {
        Guard.Against(minActiveMinutes < 0, $"'{nameof(minActiveMinutes)}' must not be negative.");

        var resolutions = (excludedResolutions ?? [])
            .Select(resolution => Guard.NotEmpty(resolution).Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new EligibilitySettings(minActiveMinutes, resolutions);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return MinActiveMinutes;
        yield return ExcludedResolutions.Count;
        foreach (var resolution in ExcludedResolutions)
        {
            yield return resolution;
        }
    }
}
