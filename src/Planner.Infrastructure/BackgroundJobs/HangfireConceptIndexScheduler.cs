using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Forecasting;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// Queues the extraction of concepts in Hangfire. A failure to queue is logged and swallowed: the extraction is an optimization of the mode
/// <c>claude</c>, never a reason to fail the sync or the change of a setting that asked for it.
/// </summary>
public sealed partial class HangfireConceptIndexScheduler : IConceptIndexScheduler
{
    private readonly IServiceProvider _services;
    private readonly ILogger<HangfireConceptIndexScheduler> _logger;

    public HangfireConceptIndexScheduler(IServiceProvider services, ILogger<HangfireConceptIndexScheduler> logger)
    {
        _services = services;
        _logger = logger;
    }

    public void Request(Guid projectId)
    {
        try
        {
            _services.GetRequiredService<IBackgroundJobClient>().Enqueue<ExtractConceptsJob>(job => job.RunAsync(projectId, CancellationToken.None));
        }
        catch (Exception ex)
        {
            LogNotQueued(_logger, ex, projectId);
        }
    }

    [LoggerMessage(EventId = 353, Level = LogLevel.Warning, Message = "The concept extraction of project {ProjectId} could not be queued")]
    private static partial void LogNotQueued(ILogger logger, Exception exception, Guid projectId);
}
