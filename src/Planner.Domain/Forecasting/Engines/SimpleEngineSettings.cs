using Planner.Domain.Common;

namespace Planner.Domain.Forecasting.Engines;

/// <summary>Thresholds of the primitive engine (configuration section <c>Forecasting:Simple</c>).</summary>
public sealed record SimpleEngineSettings(
    double MinWeight,
    double HighNEff,
    double HighMeanSimilarity,
    double MediumNEff,
    double MediumMeanSimilarity)
{
    public static SimpleEngineSettings Default { get; } = new(0.05, 6.0, 0.6, 3.0, 0.4);

    /// <summary>An empty list means the settings are valid.</summary>
    public IReadOnlyList<Violation> Validate()
    {
        var found = new List<Violation>();

        // Written as negations so that NaN fails too.
        if (!(MinWeight > 0 && MinWeight <= 1))
        {
            found.Add(new Violation("minWeight", "out_of_range"));
        }

        NonNegative("highNEff", HighNEff);
        NonNegative("highMeanSimilarity", HighMeanSimilarity);
        NonNegative("mediumNEff", MediumNEff);
        NonNegative("mediumMeanSimilarity", MediumMeanSimilarity);

        if (!found.Any(v => v.Field is "highNEff" or "mediumNEff") && HighNEff < MediumNEff)
        {
            found.Add(new Violation("highNEff", "out_of_range"));
        }

        return found;

        void NonNegative(string field, double value)
        {
            if (!(value >= 0))
            {
                found.Add(new Violation(field, "out_of_range"));
            }
        }
    }
}
