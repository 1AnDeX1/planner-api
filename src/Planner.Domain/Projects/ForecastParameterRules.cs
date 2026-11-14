namespace Planner.Domain.Projects;

/// <summary>
/// The rule of one numeric forecast parameter (docs/DATABASE.md, 4.3.1): its bounds and how to read it. <see cref="ForecastParameters.Validate"/>
/// checks the values with exactly these rules, and the API describes them to clients from the same table, so the two cannot drift apart.
/// The weights of <c>omega</c> are addressed as <c>omega.type</c> and so on, as in validation errors and in the audit log.
/// </summary>
/// <param name="Key">The name of the parameter (the field of a validation error).</param>
/// <param name="Min">The lower bound; <see cref="MinExclusive"/> says whether the value may equal it.</param>
/// <param name="Max">
/// The upper bound; <see cref="MaxExclusive"/> says whether the value may equal it. When <see cref="MustNotExceed"/> is set the upper side of
/// the value is decided by that rule instead (it is checked against the other parameter, with its own code); <paramref name="Max"/> is then
/// the highest value the other parameter can have.
/// </param>
/// <param name="Get">The current value of the key; <c>null</c> only for a nullable key that is unset.</param>
/// <param name="MinExclusive">The value must be greater than <paramref name="Min"/>.</param>
/// <param name="MaxExclusive">The value must be less than <paramref name="Max"/>.</param>
/// <param name="Nullable">The key may be <c>null</c> (<c>tauDays</c>: no decay).</param>
/// <param name="MustBeLessThan">The key whose value this one must be strictly below (<c>trustMediumFrom</c> below <c>trustHighFrom</c>).</param>
/// <param name="MustNotExceed">The key whose value this one must not exceed (<c>calibrationMin</c> within <c>calibrationWindow</c>).</param>
public sealed record ParameterRule(
    string Key,
    double Min,
    double Max,
    Func<ForecastParameters, double?> Get,
    bool MinExclusive = false,
    bool MaxExclusive = false,
    bool Nullable = false,
    string? MustBeLessThan = null,
    string? MustNotExceed = null)
{
    /// <summary>Written as negations so that <c>NaN</c> is below the minimum and above the maximum.</summary>
    public bool IsBelowMin(double value) => !(MinExclusive ? value > Min : value >= Min);

    public bool IsAboveMax(double value) => !(MaxExclusive ? value < Max : value <= Max);

    /// <summary>Whether the value breaks the range of this key alone; the cross-field rules are separate.</summary>
    public bool IsOutOfRange(double value) => IsBelowMin(value) || (MustNotExceed is null && IsAboveMax(value));
}

/// <summary>The rules of all the numeric forecast parameters, in the order of <see cref="ForecastParameters"/>.</summary>
public static class ForecastParameterRules
{
    public const string OutOfRangeCode = "out_of_range";
    public const string MustBeLessThanHighCode = "must_be_less_than_high";
    public const string MustNotExceedWindowCode = "must_not_exceed_window";

    public static IReadOnlyList<ParameterRule> All { get; } =
    [
        new("tauDays", 7, 3650, p => p.TauDays, Nullable: true),
        new("kappa", 0.5, 50, p => p.Kappa),
        new("k", 3, 50, p => p.K),
        new("omega.type", 0, 10, p => p.Omega.Type, MinExclusive: true),
        new("omega.labels", 0, 10, p => p.Omega.Labels),
        new("omega.components", 0, 10, p => p.Omega.Components),
        new("omega.complexity", 0, 10, p => p.Omega.Complexity),
        new("omega.text", 0, 10, p => p.Omega.Text),
        new("kernelMinBandwidth", 0, 1, p => p.KernelMinBandwidth, MinExclusive: true),
        new("nEffMin", 2, 10, p => p.NEffMin),
        new("nMin", 5, 500, p => p.NMin),
        new("wMax", 2, 100, p => p.WMax),
        new("nominalCoverage", 0.5, 0.95, p => p.NominalCoverage),
        new("calibrationWindow", 10, 1000, p => p.CalibrationWindow),
        new("calibrationMin", 5, 1000, p => p.CalibrationMin, MustNotExceed: "calibrationWindow"),
        new("trustHighFrom", 0, 1, p => p.TrustHighFrom, MinExclusive: true, MaxExclusive: true),
        new("trustMediumFrom", 0, 1, p => p.TrustMediumFrom, MinExclusive: true, MaxExclusive: true, MustBeLessThan: "trustHighFrom"),
        new("riskMediumFrom", 0, 1, p => p.RiskMediumFrom, MinExclusive: true, MaxExclusive: true, MustBeLessThan: "riskHighFrom"),
        new("riskHighFrom", 0, 1, p => p.RiskHighFrom, MinExclusive: true, MaxExclusive: true),
        new("rhoDefault", 0, 1, p => p.RhoDefault, MaxExclusive: true),
        new("rhoMinGroups", 2, 50, p => p.RhoMinGroups),
        new("rhoWindow", 20, 1000, p => p.RhoWindow),
        new("mcRuns", 1000, 100000, p => p.McRuns),
        new("lambda", 0, 1, p => p.Lambda),
        new("kMinGroup", 3, 20, p => p.KMinGroup),
        new("minTypeCount", 1, 50, p => p.MinTypeCount),
        new("ridge", 1e-12, 1e-3, p => p.Ridge),
    ];

    public static IReadOnlyDictionary<string, ParameterRule> ByKey { get; } =
        All.ToDictionary(rule => rule.Key, StringComparer.Ordinal);
}
