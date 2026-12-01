using Hangfire;
using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Forecasting.Model;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// Builds the cluster models of a project for its current parameters, one per variant of the features (at creation and final, plan 20), and leaves
/// them in the cache (plan 14, docs/perf.md), so that the first forecast
/// after an import or a change of the parameters does not wait for the build. Idempotent: a model that is already cached is a hit, and a build that
/// a forecast has already started is the same build (the provider shares it). It never fails what asked for it and never logs the content of an issue.
/// A forecast that comes before the job is done builds the model itself: the job is an optimisation, not a dependency.
/// </summary>
public sealed partial class BuildForecastModelJob
{
    private readonly IHistoryProvider _history;
    private readonly IForecastModelProvider _models;
    private readonly IProjectQueries _projects;
    private readonly ILogger<BuildForecastModelJob> _logger;

    /// <summary>The variants a model is built for, in this order: the default first.</summary>
    public static IReadOnlyList<FeatureVariant> Variants { get; } = [FeatureVariant.Creation, FeatureVariant.Final];

    public BuildForecastModelJob(IHistoryProvider history, IForecastModelProvider models, IProjectQueries projects, ILogger<BuildForecastModelJob> logger)
    {
        _history = history;
        _models = models;
        _projects = projects;
        _logger = logger;
    }

    // Repeating is the next trigger's job (a sync, a change of the parameters), and a forecast builds the model when it is missing.
    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(Guid projectId, CancellationToken ct)
    {
        try
        {
            var parameters = await _projects.GetForecastParametersAsync(projectId, ct);
            int? indexVersion = null;
            foreach (var variant in Variants)
            {
                // The history of the final variant fills the final features that are missing before it is read (never a partial history).
                var history = await _history.GetAsync(projectId, variant, ct);
                if (history.Issues.Count == 0 || history.NewestCompletedAt is not { } newest)
                {
                    LogSkipped(_logger, projectId, "no history");
                    return;
                }

                // The moment right after the newest issue: the model the cache keeps is valid for every forecast later than that.
                var asOf = newest.AddTicks(1);
                var model = await _models.GetAsync(history, parameters, parameters.TextMode, asOf, ct);

                // In the mode claude a forecast falls back to the model of words when the concepts are not complete: have that one ready too.
                if (parameters.TextMode == TextMode.Claude && model.TextModeUsed == TextMode.Words)
                {
                    await _models.GetAsync(history, parameters, TextMode.Words, asOf, ct);
                }

                indexVersion ??= history.IndexVersion;
            }

            LogDone(_logger, projectId, indexVersion!.Value);
        }
        catch (OperationCanceledException)
        {
            LogSkipped(_logger, projectId, "cancelled");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("does not exist", StringComparison.Ordinal))
        {
            LogSkipped(_logger, projectId, "project is gone");
        }
        catch (Exception ex)
        {
            // Only the type of the failure: an exception from the builder must not carry the text of an issue into a log.
            LogFailed(_logger, projectId, ex.GetType().Name);
        }
    }

    [LoggerMessage(EventId = 355, Level = LogLevel.Information, Message = "The cluster model of project {ProjectId} is ready for index version {IndexVersion}")]
    private static partial void LogDone(ILogger logger, Guid projectId, int indexVersion);

    [LoggerMessage(EventId = 356, Level = LogLevel.Information, Message = "The cluster model of project {ProjectId} was not built in the background: {Reason}")]
    private static partial void LogSkipped(ILogger logger, Guid projectId, string reason);

    [LoggerMessage(EventId = 357, Level = LogLevel.Warning, Message = "The background build of the cluster model of project {ProjectId} failed ({ExceptionType}); the first forecast will build it")]
    private static partial void LogFailed(ILogger logger, Guid projectId, string exceptionType);
}
