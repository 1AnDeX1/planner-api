using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Planner.Domain.Common;
using Planner.Domain.Forecasting.Model;

namespace Planner.Domain.Projects;

/// <summary>
/// Parameters of the cluster forecast (docs/forecasting.md, docs/DATABASE.md 4.3.1). Immutable; equality is structural. The order of the
/// properties is the order of the canonical JSON. <see cref="KMinGroup"/> is not a parameter of the method but of the privacy of the
/// analytics (the smallest group of people shown); it lives here because it is a setting of the project.
/// </summary>
public sealed record ForecastParameters(
    double AlphaText,
    double AlphaLabels,
    double AlphaArea,
    int NMin,
    double SMin,
    int WMax,
    double EpsBorder,
    int NCl,
    int AnalogsShown,
    double RiskMediumFrom,
    double RiskHighFrom,
    int TrustHighN,
    double TrustHighRatio,
    int TrustMediumN,
    double TrustMediumRatio,
    TextMode TextMode,
    long Seed,
    int KMinGroup)
{
    /// <summary>How far the weights of the blocks may be from 1 in total.</summary>
    public const double AlphaSumTolerance = 1e-6;

    public static ForecastParameters Default { get; } = new(
        AlphaText: 0.6,
        AlphaLabels: 0.2,
        AlphaArea: 0.2,
        NMin: 5,
        SMin: 0.2,
        WMax: 10,
        EpsBorder: 0.05,
        NCl: 10,
        AnalogsShown: 10,
        RiskMediumFrom: 0.3,
        RiskHighFrom: 0.6,
        TrustHighN: 15,
        TrustHighRatio: 3,
        TrustMediumN: 8,
        TrustMediumRatio: 5,
        TextMode: TextMode.Words,
        Seed: 42,
        KMinGroup: 5);

    /// <summary>
    /// Checks every value against its rule in <see cref="ForecastParameterRules"/> (the same table the API shows to clients);
    /// an empty list means the parameters are valid.
    /// </summary>
    public IReadOnlyList<Violation> Validate()
    {
        var found = new List<Violation>();

        foreach (var rule in ForecastParameterRules.All)
        {
            if (rule.Get(this) is { } value && rule.IsOutOfRange(value))
            {
                found.Add(new Violation(rule.Key, ForecastParameterRules.OutOfRangeCode));
            }
        }

        if (!Enum.IsDefined(TextMode))
        {
            found.Add(new Violation("textMode", ForecastParameterRules.OutOfRangeCode));
        }

        // Cross-field rules (only when the fields involved are individually valid, so a field is reported once).
        var rangeViolations = found.Select(violation => violation.Field).ToHashSet(StringComparer.Ordinal);
        foreach (var rule in ForecastParameterRules.All)
        {
            if (rule.MustBeLessThan is { } higher
                && !rangeViolations.Contains(rule.Key)
                && !rangeViolations.Contains(higher)
                && rule.Get(this)!.Value >= ForecastParameterRules.ByKey[higher].Get(this)!.Value)
            {
                found.Add(new Violation(rule.Key, ForecastParameterRules.MustBeLessThanHighCode));
            }
        }

        if (!rangeViolations.Contains("alphaText") && !rangeViolations.Contains("alphaLabels") && !rangeViolations.Contains("alphaArea")
            && Math.Abs(AlphaText + AlphaLabels + AlphaArea - 1.0) > AlphaSumTolerance)
        {
            found.Add(new Violation("alphaText", ForecastParameterRules.MustSumToOneCode));
        }

        return found;
    }

    /// <summary>
    /// Deterministic JSON: camelCase names, properties in declaration order, invariant culture, no whitespace.
    /// The input of <see cref="Hash"/>.
    /// </summary>
    public string CanonicalJson() => CanonicalJson(FeatureVariant.Creation);

    /// <summary>
    /// The canonical JSON of a forecast made with the features of <paramref name="variant"/> (plan 20): for <see cref="FeatureVariant.Creation"/>
    /// it is exactly <see cref="CanonicalJson()"/> (the hashes of the forecasts made before plan 20 do not change); for
    /// <see cref="FeatureVariant.Final"/> a last key <c>"featureVariant":"final"</c> is added.
    /// </summary>
    public string CanonicalJson(FeatureVariant variant)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("alphaText", AlphaText);
            writer.WriteNumber("alphaLabels", AlphaLabels);
            writer.WriteNumber("alphaArea", AlphaArea);
            writer.WriteNumber("nMin", NMin);
            writer.WriteNumber("sMin", SMin);
            writer.WriteNumber("wMax", WMax);
            writer.WriteNumber("epsBorder", EpsBorder);
            writer.WriteNumber("nCl", NCl);
            writer.WriteNumber("analogsShown", AnalogsShown);
            writer.WriteNumber("riskMediumFrom", RiskMediumFrom);
            writer.WriteNumber("riskHighFrom", RiskHighFrom);
            writer.WriteNumber("trustHighN", TrustHighN);
            writer.WriteNumber("trustHighRatio", TrustHighRatio);
            writer.WriteNumber("trustMediumN", TrustMediumN);
            writer.WriteNumber("trustMediumRatio", TrustMediumRatio);
            writer.WriteString("textMode", TextMode.ToString().ToLowerInvariant());
            writer.WriteNumber("seed", Seed);
            writer.WriteNumber("kMinGroup", KMinGroup);
            if (variant == FeatureVariant.Final)
            {
                writer.WriteString("featureVariant", "final");
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>SHA-256 of <see cref="CanonicalJson"/>, lower-case hex.</summary>
    public string Hash() => Hash(FeatureVariant.Creation);

    /// <summary>SHA-256 of <see cref="CanonicalJson(FeatureVariant)"/>, lower-case hex: the hash of a forecast depends on its variant.</summary>
    public string Hash(FeatureVariant variant) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalJson(variant))));

    /// <summary>The seed as the unsigned number the generator takes (the same bits).</summary>
    public ulong SeedToBits() => unchecked((ulong)Seed);

    /// <summary>The text of the mode as the API and the database spell it.</summary>
    public static string TextModeName(TextMode mode) => mode.ToString().ToLower(CultureInfo.InvariantCulture);
}
