using Planner.Application.Abstractions.Forecasting;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Analytics;

public enum HistoricalCoverageStatus
{
    Ok,

    /// <summary>Fewer than <see cref="HistoricalCoverageCalculator.SampleTarget"/> usable issues, or fewer than <see cref="HistoricalCoverageCalculator.MinEvaluated"/> that got a forecast.</summary>
    InsufficientData,
}

/// <summary>
/// How often the range P15–P85 held for the last completed issues, had they been forecast (project level only; no name, key or person).
/// <c>Coverage</c> is the share of the <c>Evaluated</c> issues whose time lies in the range; null when the data is insufficient.
/// </summary>
public sealed record HistoricalCoverageDto(
    HistoricalCoverageStatus Status,
    int SampleSize,
    int Evaluated,
    int Refused,
    double? Coverage,
    double Nominal);

/// <summary>
/// A backtest of the current model (plan 14, 6.3): for each of the last <see cref="SampleTarget"/> usable completed issues, its vector goes to the nearest
/// cluster of the model, the analogs are the cluster's issues completed before it (itself excluded), and the percentiles and the refusals are those of a
/// forecast. An approximation: the clusters come from the whole present history, not from the moment of each issue.
/// </summary>
public sealed class HistoricalCoverageCalculator
{
    public const int SampleTarget = 50;
    public const int MinEvaluated = 20;

    private readonly IForecastModelProvider _models;
    private readonly IForecastEngine _engine;

    public HistoricalCoverageCalculator(IForecastModelProvider models, IForecastEngine engine)
    {
        _models = models;
        _engine = engine;
    }

    public async Task<HistoricalCoverageDto> CalculateAsync(HistorySnapshot history, ForecastParameters parameters, DateTimeOffset now, CancellationToken ct)
    {
        var targets = history.Issues
            .Where(issue => !string.IsNullOrEmpty(issue.IssueType))
            .OrderByDescending(issue => issue.CompletedAt)
            .ThenBy(issue => issue.Key, StringComparer.Ordinal)
            .ThenBy(issue => issue.Id)
            .Take(SampleTarget)
            .ToList();

        if (targets.Count < SampleTarget)
        {
            return new HistoricalCoverageDto(HistoricalCoverageStatus.InsufficientData, targets.Count, 0, 0, null, ClusterForecastEngine.NominalCoverage);
        }

        var model = await _models.GetAsync(history, parameters, parameters.TextMode, now, ct);
        var useConcepts = model.TextModeUsed == TextMode.Claude;

        int evaluated = 0, refused = 0, hits = 0;
        foreach (var target in targets)
        {
            var request = new ForecastRequest(
                target.IssueType!,
                target.Components,
                target.Labels,
                target.Tokens,
                useConcepts ? target.Concepts ?? [] : null,
                null,
                target.CompletedAt,
                new HashSet<Guid>(),
                new HashSet<Guid>());

            var result = _engine.RunHistorical(request, model, parameters);
            if (result.Status != ForecastStatus.Ok)
            {
                refused++;
                continue;
            }

            evaluated++;
            if (result.P15Minutes <= target.TargetMinutes && target.TargetMinutes <= result.P85Minutes)
            {
                hits++;
            }
        }

        return evaluated < MinEvaluated
            ? new HistoricalCoverageDto(HistoricalCoverageStatus.InsufficientData, targets.Count, evaluated, refused, null, ClusterForecastEngine.NominalCoverage)
            : new HistoricalCoverageDto(HistoricalCoverageStatus.Ok, targets.Count, evaluated, refused, (double)hits / evaluated, ClusterForecastEngine.NominalCoverage);
    }
}
