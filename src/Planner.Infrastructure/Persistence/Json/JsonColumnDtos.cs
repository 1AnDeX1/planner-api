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

internal sealed record WorkIntervalJson(string From, string To);

internal sealed record WorkCalendarJson(string TimeZone, int[] WorkDays, WorkIntervalJson[] WorkHours, string[] Holidays)
{
    private const string TimeFormat = "HH:mm";
    private const string DateFormat = "yyyy-MM-dd";

    public static WorkCalendarJson From(WorkCalendar calendar) => new(
        calendar.TimeZoneId,
        [.. calendar.WorkDays],
        [.. calendar.WorkHours.Select(h => new WorkIntervalJson(
            h.From.ToString(TimeFormat, CultureInfo.InvariantCulture),
            h.To.ToString(TimeFormat, CultureInfo.InvariantCulture)))],
        [.. calendar.Holidays.Select(d => d.ToString(DateFormat, CultureInfo.InvariantCulture))]);

    public WorkCalendar ToDomain() => WorkCalendar.Create(
        TimeZone,
        WorkDays,
        WorkHours.Select(h => new WorkInterval(
            TimeOnly.ParseExact(h.From, TimeFormat, CultureInfo.InvariantCulture),
            TimeOnly.ParseExact(h.To, TimeFormat, CultureInfo.InvariantCulture))),
        Holidays.Select(d => DateOnly.ParseExact(d, DateFormat, CultureInfo.InvariantCulture)));
}

internal sealed record OmegaJson(double Type, double Labels, double Components, double Complexity, double Text);

internal sealed record ForecastParametersJson(
    int? TauDays,
    double Kappa,
    int K,
    OmegaJson Omega,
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
    public static ForecastParametersJson From(ForecastParameters p) => new(
        p.TauDays, p.Kappa, p.K,
        new OmegaJson(p.Omega.Type, p.Omega.Labels, p.Omega.Components, p.Omega.Complexity, p.Omega.Text),
        p.KernelMinBandwidth, p.NEffMin, p.NMin, p.WMax, p.NominalCoverage, p.CalibrationWindow, p.CalibrationMin,
        p.TrustHighFrom, p.TrustMediumFrom, p.RiskMediumFrom, p.RiskHighFrom, p.RhoDefault, p.RhoMinGroups, p.RhoWindow,
        p.McRuns, p.Lambda, p.KMinGroup, p.MinTypeCount, p.Ridge);

    public ForecastParameters ToDomain() => new(
        TauDays, Kappa, K,
        new Omega(Omega.Type, Omega.Labels, Omega.Components, Omega.Complexity, Omega.Text),
        KernelMinBandwidth, NEffMin, NMin, WMax, NominalCoverage, CalibrationWindow, CalibrationMin,
        TrustHighFrom, TrustMediumFrom, RiskMediumFrom, RiskHighFrom, RhoDefault, RhoMinGroups, RhoWindow,
        McRuns, Lambda, KMinGroup, MinTypeCount, Ridge);
}

internal sealed record EligibilitySettingsJson(int MinActiveMinutes, string[] ExcludedResolutions)
{
    public static EligibilitySettingsJson From(EligibilitySettings settings)
        => new(settings.MinActiveMinutes, [.. settings.ExcludedResolutions]);

    public EligibilitySettings ToDomain() => EligibilitySettings.Create(MinActiveMinutes, ExcludedResolutions);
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
