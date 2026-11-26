namespace Planner.Domain.Projects;

/// <summary>
/// The rule of one numeric forecast parameter (docs/DATABASE.md, 4.3.1): its bounds and how to read it. <see cref="ForecastParameters.Validate"/>
/// checks the values with exactly these rules, and the API describes them to clients from the same table, so the two cannot drift apart.
/// <c>textMode</c> is an enumeration and is not in the table; <c>seed</c> is limited to the integers a <c>double</c> holds exactly.
/// </summary>
/// <param name="Key">The name of the parameter (the field of a validation error).</param>
/// <param name="Min">The lower bound; <see cref="MinExclusive"/> says whether the value may equal it.</param>
/// <param name="Max">The upper bound; <see cref="MaxExclusive"/> says whether the value may equal it.</param>
/// <param name="Get">The current value of the key.</param>
/// <param name="MinExclusive">The value must be greater than <paramref name="Min"/>.</param>
/// <param name="MaxExclusive">The value must be less than <paramref name="Max"/>.</param>
/// <param name="MustBeLessThan">The key whose value this one must be strictly below (<c>riskMediumFrom</c> below <c>riskHighFrom</c>).</param>
public sealed record ParameterRule(
    string Key,
    double Min,
    double Max,
    Func<ForecastParameters, double?> Get,
    bool MinExclusive = false,
    bool MaxExclusive = false,
    string? MustBeLessThan = null)
{
    /// <summary>Written as negations so that <c>NaN</c> is below the minimum and above the maximum.</summary>
    public bool IsBelowMin(double value) => !(MinExclusive ? value > Min : value >= Min);

    public bool IsAboveMax(double value) => !(MaxExclusive ? value < Max : value <= Max);

    /// <summary>Whether the value breaks the range of this key alone; the cross-field rules are separate.</summary>
    public bool IsOutOfRange(double value) => IsBelowMin(value) || IsAboveMax(value);
}

/// <summary>The rules of the numeric forecast parameters, in the order of <see cref="ForecastParameters"/>.</summary>
public static class ForecastParameterRules
{
    public const string OutOfRangeCode = "out_of_range";
    public const string MustBeLessThanHighCode = "must_be_less_than_high";
    public const string MustSumToOneCode = "must_sum_to_one";

    /// <summary>2⁵³ − 1: the largest integer a double holds with its successor, so the seed stays exact when the API shows it as a number.</summary>
    public const long MaxSeed = 9007199254740991;

    public static IReadOnlyList<ParameterRule> All { get; } =
    [
        new("alphaText", 0, 1, p => p.AlphaText),
        new("alphaLabels", 0, 1, p => p.AlphaLabels),
        new("alphaArea", 0, 1, p => p.AlphaArea),
        new("nMin", 3, 500, p => p.NMin),
        new("sMin", 0, 1, p => p.SMin),
        new("wMax", 2, 1000, p => p.WMax),
        new("epsBorder", 0, 0.5, p => p.EpsBorder),
        new("nCl", 4, 1000, p => p.NCl),
        new("analogsShown", 1, 50, p => p.AnalogsShown),
        new("riskMediumFrom", 0, 1, p => p.RiskMediumFrom, MinExclusive: true, MaxExclusive: true, MustBeLessThan: "riskHighFrom"),
        new("riskHighFrom", 0, 1, p => p.RiskHighFrom, MinExclusive: true, MaxExclusive: true),
        new("trustHighN", 1, 1000, p => p.TrustHighN),
        new("trustHighRatio", 1, 100, p => p.TrustHighRatio),
        new("trustMediumN", 1, 1000, p => p.TrustMediumN),
        new("trustMediumRatio", 1, 100, p => p.TrustMediumRatio),
        new("seed", -MaxSeed, MaxSeed, p => p.Seed),
        new("kMinGroup", 3, 20, p => p.KMinGroup),
    ];

    public static IReadOnlyDictionary<string, ParameterRule> ByKey { get; } =
        All.ToDictionary(rule => rule.Key, StringComparer.Ordinal);
}
