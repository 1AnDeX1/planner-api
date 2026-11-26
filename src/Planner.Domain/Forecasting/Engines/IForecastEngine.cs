using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Domain.Forecasting.Engines;

/// <summary>
/// The forecast as a pure function: no database, no clock, no state. The model is built beforehand (and cached) by
/// <see cref="ClusterModelBuilder"/>; the engine only places the new issue in it.
/// </summary>
public interface IForecastEngine
{
    ForecastResult Run(ForecastRequest request, ClusterModel model, ForecastParameters parameters);

    /// <summary>For the backtest only: the model may know issues completed after the moment of the request (see the implementation).</summary>
    ForecastResult RunHistorical(ForecastRequest request, ClusterModel model, ForecastParameters parameters);
}
