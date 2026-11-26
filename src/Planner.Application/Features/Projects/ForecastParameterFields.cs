using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Projects;

internal enum ParameterKind
{
    Integer,
    Number,

    /// <summary>A 64-bit integer (the seed).</summary>
    Long,

    /// <summary>One of the names of <see cref="TextMode"/> in the spelling of the API (<c>words</c>, <c>claude</c>), exactly.</summary>
    TextMode,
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
    public static IReadOnlyList<ParameterField> All { get; } =
    [
        new("alphaText", ParameterKind.Number, p => p.AlphaText, (p, v) => p with { AlphaText = (double)v! }),
        new("alphaLabels", ParameterKind.Number, p => p.AlphaLabels, (p, v) => p with { AlphaLabels = (double)v! }),
        new("alphaArea", ParameterKind.Number, p => p.AlphaArea, (p, v) => p with { AlphaArea = (double)v! }),
        new("nMin", ParameterKind.Integer, p => p.NMin, (p, v) => p with { NMin = (int)v! }),
        new("sMin", ParameterKind.Number, p => p.SMin, (p, v) => p with { SMin = (double)v! }),
        new("wMax", ParameterKind.Integer, p => p.WMax, (p, v) => p with { WMax = (int)v! }),
        new("epsBorder", ParameterKind.Number, p => p.EpsBorder, (p, v) => p with { EpsBorder = (double)v! }),
        new("nCl", ParameterKind.Integer, p => p.NCl, (p, v) => p with { NCl = (int)v! }),
        new("analogsShown", ParameterKind.Integer, p => p.AnalogsShown, (p, v) => p with { AnalogsShown = (int)v! }),
        new("riskMediumFrom", ParameterKind.Number, p => p.RiskMediumFrom, (p, v) => p with { RiskMediumFrom = (double)v! }),
        new("riskHighFrom", ParameterKind.Number, p => p.RiskHighFrom, (p, v) => p with { RiskHighFrom = (double)v! }),
        new("trustHighN", ParameterKind.Integer, p => p.TrustHighN, (p, v) => p with { TrustHighN = (int)v! }),
        new("trustHighRatio", ParameterKind.Number, p => p.TrustHighRatio, (p, v) => p with { TrustHighRatio = (double)v! }),
        new("trustMediumN", ParameterKind.Integer, p => p.TrustMediumN, (p, v) => p with { TrustMediumN = (int)v! }),
        new("trustMediumRatio", ParameterKind.Number, p => p.TrustMediumRatio, (p, v) => p with { TrustMediumRatio = (double)v! }),
        new("textMode", ParameterKind.TextMode, p => ForecastParameters.TextModeName(p.TextMode), (p, v) => p with { TextMode = (TextMode)v! }),
        new("seed", ParameterKind.Long, p => p.Seed, (p, v) => p with { Seed = (long)v! }),
        new("kMinGroup", ParameterKind.Integer, p => p.KMinGroup, (p, v) => p with { KMinGroup = (int)v! }),
    ];
}
