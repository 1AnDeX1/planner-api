using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Planner.Domain.Common;

namespace Planner.Domain.Projects;

/// <summary>Feature weights of the similarity distance.</summary>
public sealed record Omega(double Type, double Labels, double Components, double Complexity, double Text);

/// <summary>
/// Parameters of the forecast model (docs/DATABASE.md, 4.3.1). Keys reserved for later plans are kept and returned in full.
/// Immutable; equality is structural. The order of the properties is the order of the canonical JSON.
/// </summary>
public sealed record ForecastParameters(
    int? TauDays,
    double Kappa,
    int K,
    Omega Omega,
    double KernelMinBandwidth,
    int NEffMin,
    int NMin,
    int WMax,
    double NominalCoverage,
    int CalibrationWindow,
    int CalibrationMin,
    double TrustHighFrom,
    double TrustMediumFrom,
    double RiskMediumFrom,
    double RiskHighFrom,
    double RhoDefault,
    int RhoMinGroups,
    int RhoWindow,
    int McRuns,
    double Lambda,
    int KMinGroup,
    int MinTypeCount,
    double Ridge)
{
    public static ForecastParameters Default { get; } = new(
        TauDays: 365,
        Kappa: 5,
        K: 10,
        Omega: new Omega(Type: 1, Labels: 1, Components: 1, Complexity: 1, Text: 2),
        KernelMinBandwidth: 0.05,
        NEffMin: 3,
        NMin: 20,
        WMax: 20,
        NominalCoverage: 0.70,
        CalibrationWindow: 60,
        CalibrationMin: 20,
        TrustHighFrom: 0.6,
        TrustMediumFrom: 0.3,
        RiskMediumFrom: 0.3,
        RiskHighFrom: 0.6,
        RhoDefault: 0.2,
        RhoMinGroups: 5,
        RhoWindow: 150,
        McRuns: 10000,
        Lambda: 0.3,
        KMinGroup: 3,
        MinTypeCount: 3,
        Ridge: 1e-9);

    /// <summary>
    /// Checks every value against its rule in <see cref="ForecastParameterRules"/> (the same table the API shows to clients);
    /// an empty list means the parameters are valid.
    /// </summary>
    public IReadOnlyList<Violation> Validate()
    {
        var found = new List<Violation>();

        if (Omega is null)
        {
            found.Add(new Violation("omega", "required"));
        }

        foreach (var rule in ForecastParameterRules.All)
        {
            if (Omega is null && rule.Key.StartsWith("omega.", StringComparison.Ordinal))
            {
                continue;
            }

            if (rule.Get(this) is { } value && rule.IsOutOfRange(value))
            {
                found.Add(new Violation(rule.Key, ForecastParameterRules.OutOfRangeCode));
            }
        }

        if (Omega is { Type: 0, Labels: 0, Components: 0, Complexity: 0, Text: 0 })
        {
            found.Add(new Violation("omega", "invalid"));
        }

        // Cross-field rules (only when the fields involved are individually valid, so a field is reported once).
        // The code is reported on the field that has to be the smaller one / the one that must not exceed.
        var rangeViolations = found.Select(violation => violation.Field).ToHashSet(StringComparer.Ordinal);
        foreach (var rule in ForecastParameterRules.All)
        {
            if (rule.MustBeLessThan is { } higher && CrossFieldBroken(rule, higher, strictly: true))
            {
                found.Add(new Violation(rule.Key, ForecastParameterRules.MustBeLessThanHighCode));
            }

            if (rule.MustNotExceed is { } limit && CrossFieldBroken(rule, limit, strictly: false))
            {
                found.Add(new Violation(rule.Key, ForecastParameterRules.MustNotExceedWindowCode));
            }
        }

        return found;

        bool CrossFieldBroken(ParameterRule rule, string otherKey, bool strictly)
        {
            if (rangeViolations.Contains(rule.Key) || rangeViolations.Contains(otherKey))
            {
                return false;
            }

            var value = rule.Get(this)!.Value;
            var other = ForecastParameterRules.ByKey[otherKey].Get(this)!.Value;
            return strictly ? value >= other : value > other;
        }
    }

    /// <summary>
    /// Deterministic JSON: camelCase names, properties in declaration order, invariant culture, no whitespace.
    /// The input of <see cref="Hash"/>.
    /// </summary>
    public string CanonicalJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            WriteNullableInt(writer, "tauDays", TauDays);
            writer.WriteNumber("kappa", Kappa);
            writer.WriteNumber("k", K);
            writer.WriteStartObject("omega");
            writer.WriteNumber("type", Omega.Type);
            writer.WriteNumber("labels", Omega.Labels);
            writer.WriteNumber("components", Omega.Components);
            writer.WriteNumber("complexity", Omega.Complexity);
            writer.WriteNumber("text", Omega.Text);
            writer.WriteEndObject();
            writer.WriteNumber("kernelMinBandwidth", KernelMinBandwidth);
            writer.WriteNumber("nEffMin", NEffMin);
            writer.WriteNumber("nMin", NMin);
            writer.WriteNumber("wMax", WMax);
            writer.WriteNumber("nominalCoverage", NominalCoverage);
            writer.WriteNumber("calibrationWindow", CalibrationWindow);
            writer.WriteNumber("calibrationMin", CalibrationMin);
            writer.WriteNumber("trustHighFrom", TrustHighFrom);
            writer.WriteNumber("trustMediumFrom", TrustMediumFrom);
            writer.WriteNumber("riskMediumFrom", RiskMediumFrom);
            writer.WriteNumber("riskHighFrom", RiskHighFrom);
            writer.WriteNumber("rhoDefault", RhoDefault);
            writer.WriteNumber("rhoMinGroups", RhoMinGroups);
            writer.WriteNumber("rhoWindow", RhoWindow);
            writer.WriteNumber("mcRuns", McRuns);
            writer.WriteNumber("lambda", Lambda);
            writer.WriteNumber("kMinGroup", KMinGroup);
            writer.WriteNumber("minTypeCount", MinTypeCount);
            writer.WriteNumber("ridge", Ridge);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>SHA-256 of <see cref="CanonicalJson"/>, lower-case hex.</summary>
    public string Hash() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson())));

    private static void WriteNullableInt(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }
}
