using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Forecasting;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>Queues <see cref="BuildForecastModelJob"/> in Hangfire. A failure to queue is logged and swallowed: the model is then built by the first forecast.</summary>
public sealed partial class HangfireForecastModelWarmer : IForecastModelWarmer
{
    private readonly IServiceProvider _services;
    private readonly ILogger<HangfireForecastModelWarmer> _logger;

    public HangfireForecastModelWarmer(IServiceProvider services, ILogger<HangfireForecastModelWarmer> logger)
    {
        _services = services;
        _logger = logger;
    }

    public void Request(Guid projectId)
    {
        try
        {
            _services.GetRequiredService<IBackgroundJobClient>().Enqueue<BuildForecastModelJob>(job => job.RunAsync(projectId, CancellationToken.None));
        }
        catch (Exception ex)
        {
            LogNotQueued(_logger, ex, projectId);
        }
    }

    [LoggerMessage(EventId = 358, Level = LogLevel.Warning, Message = "The background build of the cluster model of project {ProjectId} could not be queued")]
    private static partial void LogNotQueued(ILogger logger, Exception exception, Guid projectId);
}
