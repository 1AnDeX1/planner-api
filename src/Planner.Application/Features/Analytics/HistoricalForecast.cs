using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Analytics;

/// <summary>
/// One step of a backtest: the forecast a completed issue would have got from the model, with analogs completed before it only (never
/// itself) and no estimate of a user. The one way both backtests of the analytics ask.
/// </summary>
internal static class HistoricalForecast
{
    public static ForecastResult Of(IForecastEngine engine, ClusterModel model, ForecastParameters parameters, HistoricalIssue target)
    {
        var request = new ForecastRequest(
            target.IssueType!,
            target.Components,
            target.Labels,
            target.Tokens,
            model.TextModeUsed == TextMode.Claude ? target.Concepts ?? [] : null,
            null,
            target.CompletedAt,
            new HashSet<Guid>(),
            new HashSet<Guid>());

        return engine.RunHistorical(request, model, parameters);
    }
}
