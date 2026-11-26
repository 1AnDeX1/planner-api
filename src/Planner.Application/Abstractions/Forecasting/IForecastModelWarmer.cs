namespace Planner.Application.Abstractions.Forecasting;

/// <summary>
/// Asks for the cluster model of a project to be built in the background (the job <c>BuildForecastModelJob</c>), so that the first forecast after
/// a change finds it in the cache. The caller has already committed what the model depends on (a finished import, a change of the parameters).
/// Never throws: a job that cannot be queued is logged, and the first forecast builds the model itself, as it always could.
/// </summary>
public interface IForecastModelWarmer
{
    void Request(Guid projectId);
}
