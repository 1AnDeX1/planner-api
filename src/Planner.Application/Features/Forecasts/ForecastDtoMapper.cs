using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>
/// The one place where a stored forecast becomes its wire shape: creating, recalculating and reading all go through it, so the three
/// answers for the same revision are the same JSON. Needs the display data (key, name, address) of the issues the forecast mentions.
/// </summary>
public sealed class ForecastDtoMapper
{
    private readonly IIssueQueries _issues;

    public ForecastDtoMapper(IIssueQueries issues)
    {
        _issues = issues;
    }

    public async Task<ForecastDto> MapAsync(Prediction prediction, CancellationToken ct)
    {
        var ids = prediction.Analogs.Select(a => a.AnalogIssueId)
            .Concat(prediction.LinkedIssueId is { } linked ? new[] { linked } : [])
            .Distinct()
            .ToArray();
        var display = ids.Length == 0
            ? new Dictionary<Guid, IssueDisplay>()
            : await _issues.GetDisplayAsync(prediction.ProjectId, ids, ct);

        return Map(prediction, display);
    }

    public static ForecastDto Map(Prediction prediction, IReadOnlyDictionary<Guid, IssueDisplay> display)
    {
        var rows = prediction.Analogs.OrderBy(a => a.Rank).ToArray();
        var ok = prediction.Status == ForecastStatus.Ok;
        var actualState = ActualAvailability.Evaluate(
            prediction.LinkedExternalKey is not null,
            prediction.ActualEffortMinutes is not null,
            prediction.LinkedIssueId is { } linkedId ? display.GetValueOrDefault(linkedId)?.Actual : null);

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
                prediction.UserEstimateMinutes),
            prediction.Status,
            prediction.P15Minutes,
            prediction.P50Minutes,
            prediction.P85Minutes,
            prediction.Source,
            prediction.Confidence,
            prediction.RiskLevel is { } level && prediction.RiskExceedProbability is { } probability
                ? new ForecastRiskDto(probability, level)
                : null,
            prediction.AnalogCount,
            prediction.ClusterSize is { } size && prediction.ClusterSimilarity is { } similarity && prediction.ClusterMerged is { } merged
                ? new ForecastClusterDto(size, similarity, merged)
                : null,
            prediction.TextModeUsed is { } used
                ? new ForecastTextModeDto(prediction.Parameters.TextMode, used, prediction.TextFallback)
                : null,
            new ForecastModelDto(prediction.Engine, prediction.ModelVersion),
            prediction.AsOf,
            Domain.Forecasting.Engines.ClusterForecastEngine.NominalCoverage,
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
            prediction.LinkedSource,
            MapLinkedIssue(prediction, display),
            MapActual(prediction),
            actualState.Status,
            actualState.Reason,
            AnalogSourcesDto.Of(rows.Where(row => ok && !row.ExcludedByUser).Select(row => row.TargetSource)),
            prediction.ConfidentInTask,
            new UserActionsDto(
                [.. prediction.UserActions.Excluded.Select(item => new UserExclusionDto(item.IssueId, item.Reason, item.Note))],
                prediction.UserActions.Forced));
    }

    // Null until the import has seen the issue (the forecast may be linked to a key the tracker knows and the history does not).
    private static LinkedIssueDto? MapLinkedIssue(Prediction prediction, IReadOnlyDictionary<Guid, IssueDisplay> display)
        => prediction.LinkedIssueId is { } id && display.GetValueOrDefault(id) is { } shown
            ? new LinkedIssueDto(id, shown.Key, shown.Title, shown.Url)
            : null;

    private static ForecastActualDto? MapActual(Prediction prediction)
        => prediction.ActualEffortMinutes is { } minutes && prediction.ActualFilledAt is { } filledAt
            ? new ForecastActualDto(minutes, filledAt, prediction.WithinRange, prediction.ActualToP50, prediction.ActualToUserEstimate)
            : null;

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
            row.Similarity,
            row.TargetMinutes,
            row.TargetSource,
            row.OriginalEstimateMinutes,
            row.CompletedAt,
            row.ExcludedByUser,
            row.ExclusionReason,
            row.ExclusionNote,
            row.AddedManually,
            row.WhySimilar is { } why ? new WhySimilarDto(why.Text, why.Labels, why.Area) : null);
    }

    private static ForecastAbstainDto MapAbstain(
        Prediction prediction,
        IReadOnlyList<PredictionAnalog> rows,
        IReadOnlyDictionary<Guid, IssueDisplay> display)
        => new(
            prediction.AbstainReason ?? AbstainReason.NoHistory,
            prediction.AnalogCount,
            prediction.Parameters.NMin,
            AnalogSourcesDto.Of(rows.Where(row => row.Kind == AnalogKind.Nearest).Select(row => row.TargetSource)),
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
                    row.TargetMinutes,
                    row.TargetSource,
                    row.CompletedAt);
            })]);
}
