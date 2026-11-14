using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

internal enum ParameterKind
{
    Integer,
    Number,

    /// <summary>An integer that may be <c>null</c> (<c>tauDays</c>: null means "no decay").</summary>
    NullableInteger,
}

/// <summary>One key of the forecast parameters (docs/DATABASE.md, 4.3.1): its JSON name, its type and how to read and replace it.</summary>
internal sealed record ParameterField(
    string Name,
    ParameterKind Kind,
    Func<ForecastParameters, object?> Get,
    Func<ForecastParameters, object?, ForecastParameters> Set);

/// <summary>The keys of <see cref="ForecastParameters"/> by name, so that a partial body can be merged without reflection.</summary>
internal static class ForecastParameterFields
{
    public const string OmegaKey = "omega";

    public static IReadOnlyList<ParameterField> Flat { get; } =
    [
        new("tauDays", ParameterKind.NullableInteger, p => p.TauDays, (p, v) => p with { TauDays = (int?)v }),
        new("kappa", ParameterKind.Number, p => p.Kappa, (p, v) => p with { Kappa = (double)v! }),
        new("k", ParameterKind.Integer, p => p.K, (p, v) => p with { K = (int)v! }),
        new("kernelMinBandwidth", ParameterKind.Number, p => p.KernelMinBandwidth, (p, v) => p with { KernelMinBandwidth = (double)v! }),
        new("nEffMin", ParameterKind.Integer, p => p.NEffMin, (p, v) => p with { NEffMin = (int)v! }),
        new("nMin", ParameterKind.Integer, p => p.NMin, (p, v) => p with { NMin = (int)v! }),
        new("wMax", ParameterKind.Integer, p => p.WMax, (p, v) => p with { WMax = (int)v! }),
        new("nominalCoverage", ParameterKind.Number, p => p.NominalCoverage, (p, v) => p with { NominalCoverage = (double)v! }),
        new("calibrationWindow", ParameterKind.Integer, p => p.CalibrationWindow, (p, v) => p with { CalibrationWindow = (int)v! }),
        new("calibrationMin", ParameterKind.Integer, p => p.CalibrationMin, (p, v) => p with { CalibrationMin = (int)v! }),
        new("trustHighFrom", ParameterKind.Number, p => p.TrustHighFrom, (p, v) => p with { TrustHighFrom = (double)v! }),
        new("trustMediumFrom", ParameterKind.Number, p => p.TrustMediumFrom, (p, v) => p with { TrustMediumFrom = (double)v! }),
        new("riskMediumFrom", ParameterKind.Number, p => p.RiskMediumFrom, (p, v) => p with { RiskMediumFrom = (double)v! }),
        new("riskHighFrom", ParameterKind.Number, p => p.RiskHighFrom, (p, v) => p with { RiskHighFrom = (double)v! }),
        new("rhoDefault", ParameterKind.Number, p => p.RhoDefault, (p, v) => p with { RhoDefault = (double)v! }),
        new("rhoMinGroups", ParameterKind.Integer, p => p.RhoMinGroups, (p, v) => p with { RhoMinGroups = (int)v! }),
        new("rhoWindow", ParameterKind.Integer, p => p.RhoWindow, (p, v) => p with { RhoWindow = (int)v! }),
        new("mcRuns", ParameterKind.Integer, p => p.McRuns, (p, v) => p with { McRuns = (int)v! }),
        new("lambda", ParameterKind.Number, p => p.Lambda, (p, v) => p with { Lambda = (double)v! }),
        new("kMinGroup", ParameterKind.Integer, p => p.KMinGroup, (p, v) => p with { KMinGroup = (int)v! }),
        new("minTypeCount", ParameterKind.Integer, p => p.MinTypeCount, (p, v) => p with { MinTypeCount = (int)v! }),
        new("ridge", ParameterKind.Number, p => p.Ridge, (p, v) => p with { Ridge = (double)v! }),
    ];

    /// <summary>The weights of <c>omega</c>, addressed as <c>omega.type</c> and so on in errors and in the audit log.</summary>
    public static IReadOnlyList<ParameterField> Omega { get; } =
    [
        new("type", ParameterKind.Number, p => p.Omega.Type, (p, v) => p with { Omega = p.Omega with { Type = (double)v! } }),
        new("labels", ParameterKind.Number, p => p.Omega.Labels, (p, v) => p with { Omega = p.Omega with { Labels = (double)v! } }),
        new("components", ParameterKind.Number, p => p.Omega.Components, (p, v) => p with { Omega = p.Omega with { Components = (double)v! } }),
        new("complexity", ParameterKind.Number, p => p.Omega.Complexity, (p, v) => p with { Omega = p.Omega with { Complexity = (double)v! } }),
        new("text", ParameterKind.Number, p => p.Omega.Text, (p, v) => p with { Omega = p.Omega with { Text = (double)v! } }),
    ];

    /// <summary>The keys the primitive engine reads (plan 07); the others are stored for the real engine and have no effect yet.</summary>
    public static IReadOnlyList<string> ActiveInCurrentEngine { get; } = ["k", "nMin", "wMax", "omega", "riskMediumFrom", "riskHighFrom"];
}
