using Hangfire;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Infrastructure.Forecasting.Anthropic;

namespace Planner.Infrastructure.BackgroundJobs;

/// <summary>
/// Extracts the concepts of the usable issues of a project that have none of the current version, in batches, with a few requests at once
/// (plan 14, stage C). Idempotent and resumable: the issues done are saved after every wave, so a run that stops (the service is down, the
/// process dies) leaves its work behind and the next run takes the rest. It never fails a sync and never touches the results of the mode
/// <c>words</c>: when the service is down it ends quietly and the forecasts fall back to words by themselves. At the end the index version of the
/// project is raised, so that the history and the model that were cached without these concepts are built again.
/// Nothing of the issues is logged: only counts.
/// </summary>
public sealed partial class ExtractConceptsJob
{
    private readonly IConceptIndexStore _store;
    private readonly ITextConceptExtractor _extractor;
    private readonly IProjectQueries _projects;
    private readonly IForecastModelWarmer _modelWarmer;
    private readonly IProjectRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IOptions<AnthropicOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ExtractConceptsJob> _logger;

    public ExtractConceptsJob(
        IConceptIndexStore store,
        ITextConceptExtractor extractor,
        IProjectQueries projects,
        IForecastModelWarmer modelWarmer,
        IProjectRepository repository,
        IUnitOfWork unitOfWork,
        IOptions<AnthropicOptions> options,
        TimeProvider time,
        ILogger<ExtractConceptsJob> logger)
    {
        _store = store;
        _extractor = extractor;
        _projects = projects;
        _modelWarmer = modelWarmer;
        _repository = repository;
        _unitOfWork = unitOfWork;
        _options = options;
        _time = time;
        _logger = logger;
    }

    // Repeating is the next trigger's job (a sync, a switch of the mode): Hangfire does not retry.
    [AutomaticRetry(Attempts = 0)]
    public async Task RunAsync(Guid projectId, CancellationToken ct)
    {
        if (!_extractor.IsConfigured)
        {
            LogSkipped(_logger, projectId, "no key");
            return;
        }

        var parameters = await SafeParametersAsync(projectId, ct);
        if (parameters is null || parameters.TextMode != TextMode.Claude)
        {
            LogSkipped(_logger, projectId, "text mode is not claude");
            return;
        }

        var options = _options.Value;
        var batchSize = Math.Max(1, options.BatchSize);
        var concurrency = Math.Max(1, options.MaxConcurrency);
        var version = _extractor.Version;
        var saved = 0;

        while (!ct.IsCancellationRequested)
        {
            var wave = await _store.ListMissingAsync(projectId, version, batchSize * concurrency, ct);
            if (wave.Count == 0)
            {
                break;
            }

            var results = await ExtractWaveAsync(wave, batchSize, concurrency, ct);
            var concepts = new Dictionary<Guid, IReadOnlyList<string>>();
            var failure = (ConceptFailure?)null;
            foreach (var (batch, answer) in results)
            {
                if (answer.Failure is { } failed)
                {
                    failure ??= failed;
                    continue;
                }

                // A task the model skipped in a good answer is stored as having none: asking again would get the same.
                for (var i = 0; i < batch.Count; i++)
                {
                    concepts[batch[i].IssueId] = answer.Concepts.TryGetValue(IdOf(i), out var list) ? list : [];
                }
            }

            await _store.SaveAsync(concepts, version, _time.GetUtcNow(), ct);
            saved += concepts.Count;

            if (failure is not null)
            {
                LogStopped(_logger, projectId, failure.Value.ToString(), saved);
                break;
            }
        }

        if (saved > 0)
        {
            await RaiseIndexVersionAsync(projectId, ct);

            // The history changed under the model (the concepts are in it now): the new one is built in the background.
            _modelWarmer.Request(projectId);
        }

        LogDone(_logger, projectId, saved);
    }

    private async Task<IReadOnlyList<(IReadOnlyList<ConceptCandidate> Batch, ConceptExtraction Answer)>> ExtractWaveAsync(
        IReadOnlyList<ConceptCandidate> wave,
        int batchSize,
        int concurrency,
        CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(concurrency);
        var tasks = wave.Chunk(batchSize).Select(async chunk =>
        {
            await gate.WaitAsync(ct);
            try
            {
                IReadOnlyList<ConceptCandidate> batch = chunk;
                var sources = batch.Select((candidate, index) => new ConceptSource(IdOf(index), candidate.Summary, candidate.Description)).ToList();
                return (Batch: batch, Answer: await _extractor.ExtractAsync(sources, ct));
            }
            finally
            {
                gate.Release();
            }
        });

        return await Task.WhenAll(tasks);
    }

    // The service never sees an internal id: a task is its position in the batch.
    private static string IdOf(int index) => (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<ForecastParameters?> SafeParametersAsync(Guid projectId, CancellationToken ct)
    {
        try
        {
            return await _projects.GetForecastParametersAsync(projectId, ct);
        }
        catch (InvalidOperationException)
        {
            // The project was deleted since the job was queued.
            return null;
        }
    }

    private async Task RaiseIndexVersionAsync(Guid projectId, CancellationToken ct)
        => await _unitOfWork.ExecuteAsync(
            async token =>
            {
                if (await _repository.GetAsync(projectId, token) is { } project)
                {
                    project.BumpIndexVersion(_time.GetUtcNow());
                }

                return Result.Success(Unit.Value);
            },
            ct);

    [LoggerMessage(EventId = 350, Level = LogLevel.Information, Message = "Concept extraction of project {ProjectId} skipped: {Reason}")]
    private static partial void LogSkipped(ILogger logger, Guid projectId, string reason);

    [LoggerMessage(EventId = 351, Level = LogLevel.Warning, Message = "Concept extraction of project {ProjectId} stopped ({Failure}) after {Saved} issues; the next run takes the rest")]
    private static partial void LogStopped(ILogger logger, Guid projectId, string failure, int saved);

    [LoggerMessage(EventId = 352, Level = LogLevel.Information, Message = "Concept extraction of project {ProjectId} done: {Saved} issues")]
    private static partial void LogDone(ILogger logger, Guid projectId, int saved);
}
