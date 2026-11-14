using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;

namespace Planner.Domain.Forecasting.Engines;

/// <summary>
/// The forecast as a pure function: no database, no clock, no randomness, no state. The contract is stable; a later engine adds
/// calibration as an optional fourth parameter whose default is null, so calls with three arguments stay valid.
/// </summary>
public interface IForecastEngine
{
    ForecastResult Run(ForecastRequest request, HistorySnapshot history, ForecastParameters parameters);
}
