using System.Diagnostics.CodeAnalysis;
using Planner.Domain.Common;

namespace Planner.Domain.Projects;

/// <summary>A range of story points (inclusive on both ends) that maps to a complexity level 1..10.</summary>
public readonly record struct ComplexityRule(decimal From, decimal To, int Level);

/// <summary>Maps story points to a complexity level 1..10 by non-overlapping inclusive ranges.</summary>
public sealed class ComplexityMapping : ValueObject
{
    public const int MaxRules = 50;
    public const int MinLevel = 1;
    public const int MaxLevel = 10;

    private ComplexityMapping(ComplexitySource source, DateTimeOffset? builtAt, ComplexityRule[] rules)
    {
        Source = source;
        BuiltAt = builtAt;
        Rules = rules;
    }

    /// <summary>No rules, source <see cref="ComplexitySource.Auto"/>: every issue has an unknown complexity.</summary>
    public static ComplexityMapping Empty { get; } = new(ComplexitySource.Auto, null, []);

    public ComplexitySource Source { get; }

    public DateTimeOffset? BuiltAt { get; }

    /// <summary>Rules ordered by <see cref="ComplexityRule.From"/>.</summary>
    public IReadOnlyList<ComplexityRule> Rules { get; }

    public static ComplexityMapping Create(ComplexitySource source, DateTimeOffset? builtAt, IEnumerable<ComplexityRule>? rules)
        => TryCreate(source, builtAt, rules, out var value, out var violations)
            ? value
            : throw new DomainException("Invalid complexity mapping: " + string.Join(", ", violations.Select(v => $"{v.Field}={v.Code}")));

    public static bool TryCreate(
        ComplexitySource source,
        DateTimeOffset? builtAt,
        IEnumerable<ComplexityRule>? rules,
        [NotNullWhen(true)] out ComplexityMapping? value,
        out IReadOnlyList<Violation> violations)
    {
        var found = new List<Violation>();
        var sorted = (rules ?? []).OrderBy(rule => rule.From).ThenBy(rule => rule.To).ToArray();

        if (sorted.Length > MaxRules)
        {
            found.Add(new Violation("rules", "out_of_range"));
        }

        for (var i = 0; i < sorted.Length; i++)
        {
            var rule = sorted[i];
            if (rule.Level is < MinLevel or > MaxLevel)
            {
                found.Add(new Violation($"rules[{i}].level", "out_of_range"));
            }

            if (rule.From < 0)
            {
                found.Add(new Violation($"rules[{i}].from", "out_of_range"));
            }

            if (rule.From > rule.To)
            {
                found.Add(new Violation($"rules[{i}].to", "invalid"));
            }

            if (i > 0 && rule.From <= sorted[i - 1].To)
            {
                found.Add(new Violation($"rules[{i}].from", "overlap"));
            }
        }

        violations = found;
        value = found.Count == 0 ? new ComplexityMapping(source, builtAt, sorted) : null;
        return value is not null;
    }

    /// <summary>Complexity level of the story points, or null when they are unknown or outside every range.</summary>
    public int? Map(decimal? storyPoints)
    {
        if (storyPoints is not { } points)
        {
            return null;
        }

        foreach (var rule in Rules)
        {
            if (points >= rule.From && points <= rule.To)
            {
                return rule.Level;
            }
        }

        return null;
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Source;
        yield return BuiltAt;
        yield return Rules.Count;
        foreach (var rule in Rules)
        {
            yield return rule;
        }
    }
}
