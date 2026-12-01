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

    /// <summary>The backtest in the variant of <paramref name="history"/>.</summary>
    public Task<HistoricalCoverageDto> CalculateAsync(HistorySnapshot history, ForecastParameters parameters, DateTimeOffset now, CancellationToken ct)
        => CalculateAsync(history, history.Variant, parameters, now, ct);

    /// <summary>
    /// The backtest in <paramref name="variant"/> (plan 20): the model and the features of every target are those of that variant, so
    /// <paramref name="history"/> must be of it. The card "check on recent issues" uses <see cref="FeatureVariant.Creation"/>. A backtest of
    /// <see cref="FeatureVariant.Final"/> is optimistic: the final text of a target holds what was learned only by doing the work.
    /// </summary>
    public async Task<HistoricalCoverageDto> CalculateAsync(
        HistorySnapshot history,
        FeatureVariant variant,
        ForecastParameters parameters,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (history.Variant != variant)
        {
            throw new ArgumentException($"The history is of the variant {history.Variant}, not {variant}.", nameof(history));
        }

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

        int evaluated = 0, refused = 0, hits = 0;
        foreach (var target in targets)
        {
            var result = HistoricalForecast.Of(_engine, model, parameters, target);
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
