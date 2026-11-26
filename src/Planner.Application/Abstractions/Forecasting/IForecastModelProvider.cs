using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Application.Abstractions.Forecasting;

/// <summary>Supplies the model of clusters a forecast is made with (docs/forecasting.md): built lazily from a snapshot of the history and cached.</summary>
public interface IForecastModelProvider
{
    /// <summary>
    /// The model of <paramref name="history"/> for a forecast at <paramref name="asOf"/>, with the text compared the way
    /// <paramref name="mode"/> asks (the model may fall back to words: see <see cref="ClusterModel.TextModeUsed"/>). A model cached by
    /// <c>(project, index version, model parameters, mode)</c> is used when <paramref name="asOf"/> is later than every issue of the history
    /// (then it holds the whole history); an earlier moment (recalculating an old forecast) builds a model that is not kept. Concurrent
    /// requests for the same model wait for one build.
    /// </summary>
    Task<ClusterModel> GetAsync(HistorySnapshot history, ForecastParameters parameters, TextMode mode, DateTimeOffset asOf, CancellationToken ct);
}
