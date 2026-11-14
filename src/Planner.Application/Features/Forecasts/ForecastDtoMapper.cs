using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>
/// The one place where a stored forecast becomes its wire shape: creating, recalculating and reading all go through it, so the three
/// answers for the same revision are the same JSON. Needs the display data (key, name, address) of the issues the forecast mentions.
/// </summary>
public sealed class ForecastDtoMapper(IIssueQueries issues)
{
    public async Task<ForecastDto> MapAsync(Prediction prediction, CancellationToken ct)
    {
        var ids = prediction.Analogs.Select(a => a.AnalogIssueId)
            .Concat(prediction.LinkedIssueId is { } linked ? new[] { linked } : [])
            .Distinct()
            .ToArray();
        var display = ids.Length == 0
            ? new Dictionary<Guid, IssueDisplay>()
            : await issues.GetDisplayAsync(prediction.ProjectId, ids, ct);

        return Map(prediction, display);
    }

    public static ForecastDto Map(Prediction prediction, IReadOnlyDictionary<Guid, IssueDisplay> display)
    {
        var rows = prediction.Analogs.OrderBy(a => a.Rank).ToArray();
        var ok = prediction.Status == ForecastStatus.Ok;

        return new ForecastDto(
            prediction.Id,
            prediction.ProjectId,
            prediction.Revision,
            prediction.CreatedAt,
            prediction.UpdatedAt,
            new ForecastInputDto(
                prediction.Title,
                prediction.Description,
                prediction.IssueType,
                prediction.Components,
                prediction.Labels,
                prediction.Complexity,
                prediction.UserEstimateMinutes),
            prediction.Status,
            prediction.P15Minutes,
            prediction.P50Minutes,
            prediction.P85Minutes,
            prediction.Source,
            prediction.Confidence,
            prediction.Z,
            prediction.RiskLevel is { } level && prediction.RiskExceedProbability is { } probability
                ? new ForecastRiskDto(probability, level)
                : null,
            prediction.EffectiveAnalogCount,
            new ForecastCalibrationDto(prediction.Calibrated, prediction.CalibrationQHat, prediction.CalibrationSampleSize),
            prediction.Breakdown is { } breakdown ? Map(breakdown) : null,
            new ForecastModelDto(prediction.Engine, prediction.ModelVersion),
            prediction.AsOf,
            SimpleEngineNominalCoverage(prediction),
            ok ? [.. rows.Select(row => MapAnalog(row, display))] : [],
            ok ? null : MapAbstain(prediction, rows, display),
            prediction.PreviousResult is { } previous
                ? new ForecastPreviousDto(
                    previous.Revision,
                    previous.P15Minutes,
                    previous.P50Minutes,
                    previous.P85Minutes,
                    previous.RiskLevel,
                    previous.ExceedProbability,
                    previous.Source)
                : null,
            prediction.LinkedExternalKey,
            MapLinkedIssue(prediction, display),
            MapActual(prediction));
    }

    // Null until the import has seen the issue (the forecast may be linked to a key the tracker knows and the history does not).
    private static LinkedIssueDto? MapLinkedIssue(Prediction prediction, IReadOnlyDictionary<Guid, IssueDisplay> display)
        => prediction.LinkedIssueId is { } id && display.GetValueOrDefault(id) is { } shown
            ? new LinkedIssueDto(id, shown.Key, shown.Title, shown.Url)
            : null;

    private static ForecastActualDto? MapActual(Prediction prediction)
        => prediction.ActualActiveMinutes is { } minutes && prediction.ActualFilledAt is { } filledAt
            ? new ForecastActualDto(minutes, filledAt, prediction.WithinRange, prediction.ActualToP50, prediction.ActualToUserEstimate)
            : null;

    // The nominal coverage is a constant of the engine that made the forecast, and the engine is named in the record.
    private static double SimpleEngineNominalCoverage(Prediction prediction)
        => prediction.Engine == Domain.Forecasting.Engines.SimpleForecastEngine.EngineName
            ? Domain.Forecasting.Engines.SimpleForecastEngine.NominalCoverage
            : prediction.Parameters.NominalCoverage;

    private static AnalogDto MapAnalog(PredictionAnalog row, IReadOnlyDictionary<Guid, IssueDisplay> display)
    {
        var shown = display.GetValueOrDefault(row.AnalogIssueId);
        return new AnalogDto(
            row.AnalogIssueId,
            shown?.Key ?? string.Empty,
            shown?.Title ?? string.Empty,
            shown?.Url ?? string.Empty,
            shown?.IssueType,
            row.Rank,
            row.Distance,
            row.Similarity,
            row.Weight,
            row.ActiveMinutes,
            row.OriginalEstimateMinutes,
            row.CompletedAt,
            row.ExcludedByUser,
            row.ExclusionReason,
            row.ExclusionNote,
            row.AddedManually,
            row.WeightHint,
            [.. row.WhySimilar.Select(reason => new WhySimilarDto(reason.Code, reason.Value))],
            row.Contribution is { } c ? new ContributionDto(c.Type, c.Labels, c.Components, c.Complexity, c.Text) : null);
    }

    private static ForecastAbstainDto MapAbstain(
        Prediction prediction,
        IReadOnlyList<PredictionAnalog> rows,
        IReadOnlyDictionary<Guid, IssueDisplay> display)
        => new(
            prediction.AbstainReason ?? AbstainReason.NoHistory,
            prediction.UsableIssueCount,
            prediction.Parameters.NMin,
            [.. rows.Where(row => row.Kind == AnalogKind.Nearest).Select(row =>
            {
                var shown = display.GetValueOrDefault(row.AnalogIssueId);
                return new NearestIssueDto(
                    row.AnalogIssueId,
                    shown?.Key ?? string.Empty,
                    shown?.Title ?? string.Empty,
                    shown?.Url ?? string.Empty,
                    row.Rank,
                    row.Similarity,
                    row.ActiveMinutes,
                    row.CompletedAt);
            })]);

    private static ForecastBreakdownDto Map(ForecastBreakdown breakdown)
        => new(
            Map(breakdown.MethodA),
            breakdown.MethodB is { } methodB ? Map(methodB) : null,
            breakdown.Kappa,
            breakdown.TauDays);

    private static ForecastMethodDto Map(MethodEstimate estimate) => new(estimate.P50Minutes, estimate.Sigma, estimate.NEff);
}
