using System.Globalization;
using System.Text.Json;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Json;

// Persistence shapes of the jsonb columns. Their form is fixed by docs/DATABASE.md (4.3, 4.3.1, 4.3.2); the domain
// types stay free of serializer details. Names are camelCase through JsonColumn.Options.

internal static class JsonColumn
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json)
        => JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidOperationException($"The jsonb value is not a valid {typeof(T).Name}.");
}

/// <summary>
/// The stored form of the forecast parameters. Every member may be missing: a project's value is reset by the migration of plan 14, but
/// a forecast saved before it keeps the keys of the earlier engine, which are ignored here, and the new ones are filled in from the
/// defaults. Reading never fails for the keys of an older version.
/// </summary>
internal sealed record ForecastParametersJson(
    double? AlphaText,
    double? AlphaLabels,
    double? AlphaArea,
    int? NMin,
    double? SMin,
    int? WMax,
    double? EpsBorder,
    int? NCl,
    int? AnalogsShown,
    double? RiskMediumFrom,
    double? RiskHighFrom,
    int? TrustHighN,
    double? TrustHighRatio,
    int? TrustMediumN,
    double? TrustMediumRatio,
    string? TextMode,
    long? Seed,
    int? KMinGroup)
{
    public static ForecastParametersJson From(ForecastParameters p) => new(
        p.AlphaText, p.AlphaLabels, p.AlphaArea, p.NMin, p.SMin, p.WMax, p.EpsBorder, p.NCl, p.AnalogsShown,
        p.RiskMediumFrom, p.RiskHighFrom, p.TrustHighN, p.TrustHighRatio, p.TrustMediumN, p.TrustMediumRatio,
        ForecastParameters.TextModeName(p.TextMode), p.Seed, p.KMinGroup);

    public ForecastParameters ToDomain()
    {
        var d = ForecastParameters.Default;
        return new ForecastParameters(
            AlphaText ?? d.AlphaText,
            AlphaLabels ?? d.AlphaLabels,
            AlphaArea ?? d.AlphaArea,
            NMin ?? d.NMin,
            SMin ?? d.SMin,
            WMax ?? d.WMax,
            EpsBorder ?? d.EpsBorder,
            NCl ?? d.NCl,
            AnalogsShown ?? d.AnalogsShown,
            RiskMediumFrom ?? d.RiskMediumFrom,
            RiskHighFrom ?? d.RiskHighFrom,
            TrustHighN ?? d.TrustHighN,
            TrustHighRatio ?? d.TrustHighRatio,
            TrustMediumN ?? d.TrustMediumN,
            TrustMediumRatio ?? d.TrustMediumRatio,
            string.Equals(TextMode, "claude", StringComparison.Ordinal) ? Planner.Domain.Forecasting.Model.TextMode.Claude : Planner.Domain.Forecasting.Model.TextMode.Words,
            Seed ?? d.Seed,
            KMinGroup ?? d.KMinGroup);
    }
}

internal sealed record EligibilitySettingsJson(int MinTargetMinutes, string[] ExcludedResolutions)
{
    public static EligibilitySettingsJson From(EligibilitySettings settings)
        => new(settings.MinTargetMinutes, [.. settings.ExcludedResolutions]);

    public EligibilitySettings ToDomain() => EligibilitySettings.Create(MinTargetMinutes, ExcludedResolutions);
}

internal sealed record ComplexityRuleJson(decimal From, decimal To, int Level);

internal sealed record ComplexityMappingJson(string Source, string? BuiltAt, ComplexityRuleJson[] Rules)
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static ComplexityMappingJson From(ComplexityMapping mapping) => new(
        mapping.Source == ComplexitySource.Auto ? "auto" : "manual",
        mapping.BuiltAt?.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture),
        [.. mapping.Rules.Select(r => new ComplexityRuleJson(r.From, r.To, r.Level))]);

    public ComplexityMapping ToDomain() => ComplexityMapping.Create(
        Source switch
        {
            "auto" => ComplexitySource.Auto,
            "manual" => ComplexitySource.Manual,
            _ => throw new InvalidOperationException($"Unknown complexity mapping source '{Source}'."),
        },
        BuiltAt is null ? null : DateTimeOffset.Parse(BuiltAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
        Rules.Select(r => new ComplexityRule(r.From, r.To, r.Level)));
}
