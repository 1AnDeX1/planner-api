using Planner.Domain.Projects;

namespace Planner.Domain.Issues;

/// <summary>Builds the initial story points -> complexity mapping from the ranks of the story points of completed issues.</summary>
public static class ComplexityMappingBuilder
{
    public const int MinSamples = 5;

    /// <summary>The upper end of the last rule: the rules cover the whole scale.</summary>
    public const decimal ScaleEnd = 99999.99m;

    private const decimal IntegerStep = 1m;
    private const decimal FractionalStep = 0.01m;

    /// <summary>
    /// <c>F(v) = (count below v + half the count equal to v) / n</c> and <c>level = clamp(round(1 + 9 F), 1, 10)</c>,
    /// rounding half away from zero, in <see cref="decimal"/>. Neighbouring values with the same level become one rule;
    /// the rules start at 0, follow each other without gaps and the last one ends at <see cref="ScaleEnd"/>.
    /// Fewer than <see cref="MinSamples"/> values give <see cref="ComplexityMapping.Empty"/>.
    /// </summary>
    public static ComplexityMapping Build(IReadOnlyCollection<decimal> storyPoints, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(storyPoints);

        var n = storyPoints.Count;
        if (n < MinSamples)
        {
            return ComplexityMapping.Empty;
        }

        var step = storyPoints.All(value => value == decimal.Truncate(value)) ? IntegerStep : FractionalStep;

        var groups = storyPoints
            .GroupBy(value => value)
            .OrderBy(group => group.Key)
            .Select(group => (Value: group.Key, Count: group.Count()))
            .ToArray();

        // (first value of the rule, level), neighbouring equal levels merged.
        var starts = new List<(decimal From, int Level)>();
        var below = 0;
        foreach (var (value, count) in groups)
        {
            var rank = (below + 0.5m * count) / n;
            var level = (int)Math.Clamp(
                Math.Round(1 + 9 * rank, MidpointRounding.AwayFromZero),
                ComplexityMapping.MinLevel,
                ComplexityMapping.MaxLevel);
            below += count;

            if (starts.Count == 0 || starts[^1].Level != level)
            {
                starts.Add((value, level));
            }
        }

        var rules = new List<ComplexityRule>(starts.Count);
        for (var i = 0; i < starts.Count; i++)
        {
            var from = i == 0 ? 0m : starts[i].From;
            var to = i == starts.Count - 1 ? ScaleEnd : starts[i + 1].From - step;
            rules.Add(new ComplexityRule(from, to, starts[i].Level));
        }

        return ComplexityMapping.Create(ComplexitySource.Auto, now, rules);
    }
}
