using Planner.Application.Abstractions.Forecasting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Domain.Sync;

namespace Planner.Application.Features.Sync;

/// <summary>
/// Executes a queued sync run: full or incremental import of completed issues, or a recomputation. Not a public use case (no
/// endpoint, no authorization): access was checked when the run was created. Not an <see cref="ICommandHandler{TCommand, TResult}"/>
/// either, because a run is many transactions (one per batch), not one. The state of the run (and nothing else) says how it went:
/// batches that were saved stay saved when the run fails, and the run can be repeated, because the import is an upsert.
/// </summary>
public sealed partial class RunSyncHandler
{
    /// <summary>An incremental run reads from this long before the watermark, so that an update that was not yet visible is not missed.</summary>
    public static readonly TimeSpan IncrementalOverlap = TimeSpan.FromMinutes(10);

    private readonly IUnitOfWork _unitOfWork;
    private readonly ISyncRunRepository _runs;
    private readonly IProjectRepository _projects;
    private readonly ITrackerConnectionRepository _connections;
    private readonly ITrackerAdapterFactory _adapters;
    private readonly IConnectionInfoFactory _infos;
    private readonly IssueImporter _importer;
    private readonly RecomputeService _recompute;
    private readonly IIssueRepository _issues;
    private readonly IImportQueries _queries;
    private readonly IRecomputeRequester _recomputeRequester;
    private readonly IPredictionFeedback _feedback;
    private readonly IConceptIndexScheduler _conceptIndex;
    private readonly IForecastModelWarmer _modelWarmer;
    private readonly IOptions<SyncOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RunSyncHandler> _logger;

    public RunSyncHandler(
        IUnitOfWork unitOfWork,
        ISyncRunRepository runs,
        IProjectRepository projects,
        ITrackerConnectionRepository connections,
        ITrackerAdapterFactory adapters,
        IConnectionInfoFactory infos,
        IssueImporter importer,
        RecomputeService recompute,
        IIssueRepository issues,
        IImportQueries queries,
        IRecomputeRequester recomputeRequester,
        IPredictionFeedback feedback,
        IConceptIndexScheduler conceptIndex,
        IForecastModelWarmer modelWarmer,
        IOptions<SyncOptions> options,
        TimeProvider timeProvider,
        ILogger<RunSyncHandler> logger)
    {
        _unitOfWork = unitOfWork;
        _runs = runs;
        _projects = projects;
        _connections = connections;
        _adapters = adapters;
        _infos = infos;
        _importer = importer;
        _recompute = recompute;
        _issues = issues;
        _queries = queries;
        _recomputeRequester = recomputeRequester;
        _feedback = feedback;
        _conceptIndex = conceptIndex;
        _modelWarmer = modelWarmer;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task RunAsync(Guid syncRunId, CancellationToken ct)
    {
        var run = await _runs.GetAsync(syncRunId, ct);
        if (run is null)
        {
            LogRunMissing(_logger, syncRunId);
            return;
        }

        if (!run.IsActive)
        {
            LogRunFinished(_logger, syncRunId, run.Status);
            return;
        }

        var projectId = run.ProjectId;
        var progress = new RunProgress();
        try
        {
            LogRunStarted(_logger, syncRunId, projectId, run.Kind);
            var failure = await ExecuteAsync(syncRunId, projectId, run.Kind, progress, ct);
            if (failure is not null)
            {
                await FailAsync(syncRunId, projectId, failure.Code, progress, run.Kind);
                return;
            }

            await RequestRecomputeIfStaleAsync(projectId, ct);

            // The run is committed: the concepts of the issues it brought can be extracted now (a no-op unless the project compares by concepts).
            // A failure to queue the job is the scheduler's to log; it never fails a run that succeeded.
            _conceptIndex.Request(projectId);

            // The same for the cluster model: it is built in the background for the new version of the history (it is cached; a forecast that comes first builds it itself).
            _modelWarmer.Request(projectId);
        }
        catch (OperationCanceledException)
        {
            await CancelAsync(syncRunId, projectId, progress);
            throw;
        }
        catch (Exception ex)
        {
            LogRunCrashed(_logger, ex, syncRunId);
            await FailAsync(syncRunId, projectId, SyncErrors.UnexpectedCode, progress, run.Kind);
        }
    }

    private async Task<Error?> ExecuteAsync(Guid runId, Guid projectId, SyncKind kind, RunProgress progress, CancellationToken ct)
    {
        var project = await _projects.GetAsync(projectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        if (kind == SyncKind.Incremental && project.LastFullSyncAt is null)
        {
            return Error.Unexpected(SyncErrors.UnexpectedCode);
        }

        await UpdateRunAsync(runId, run => run.Start(_timeProvider.GetUtcNow(), project.SyncWatermark), ct);

        ImportContext? context = null;
        if (kind != SyncKind.Recompute)
        {
            var connection = await _connections.GetAsync(project.ConnectionId, ct);
            var adapter = connection is null ? null : _adapters.Get(connection.Type);
            if (connection is null || adapter is null)
            {
                return TrackerErrors.Unavailable();
            }

            var info = _infos.Create(connection);
            if (info.IsFailure)
            {
                return info.Error!;
            }

            context = new ImportContext(adapter, info.Value);
        }

        var failure = kind switch
        {
            SyncKind.Full => await FullAsync(runId, project, context!, progress, ct),
            SyncKind.Incremental => await IncrementalAsync(runId, project, context!, progress, ct),
            _ => await RecomputeAsync(runId, project, progress, ct),
        };

        return failure ?? await SucceedAsync(runId, project, kind, progress, ct);
    }

    private async Task<Error?> FullAsync(Guid runId, Project project, ImportContext context, RunProgress progress, CancellationToken ct)
    {
        var listed = new List<string>();
        var listedSet = new HashSet<string>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            var page = await context.Adapter.ListCompletedIssueIdsAsync(context.Connection, project.ExternalKey, null, token, ct);
            if (page.IsFailure)
            {
                return page.Error;
            }

            foreach (var id in page.Value.Ids.Where(listedSet.Add))
            {
                listed.Add(id);
            }

            token = page.Value.NextPageToken;
        }
        while (token is not null);

        var imported = await FetchAndImportAsync(runId, project, context, listed, progress, ct);
        if (imported.IsFailure)
        {
            return imported.Error;
        }

        // Stored issues that are no longer in the list of completed ones were reopened or deleted. Ask for them by id:
        // the ones the tracker still knows are imported as they are now, the others are marked as deleted.
        var missing = (await _queries.ListStoredExternalIdsAsync(project.Id, ct)).Where(id => !listedSet.Contains(id)).ToList();
        var seenAgain = await FetchAndImportAsync(runId, project, context, missing, progress, ct);
        if (seenAgain.IsFailure)
        {
            return seenAgain.Error;
        }

        var deleted = await MarkDeletedAsync(project.Id, [.. missing.Where(id => !seenAgain.Value.Contains(id))], ct);
        if (deleted.IsFailure)
        {
            return deleted.Error;
        }

        return await BuildComplexityMappingAsync(project, progress, ct);
    }

    private async Task<Error?> IncrementalAsync(Guid runId, Project project, ImportContext context, RunProgress progress, CancellationToken ct)
    {
        var since = project.SyncWatermark - IncrementalOverlap;
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            var page = await context.Adapter.ListCompletedIssueIdsAsync(context.Connection, project.ExternalKey, since, token, ct);
            if (page.IsFailure)
            {
                return page.Error;
            }

            ids.AddRange(page.Value.Ids.Where(seen.Add));
            token = page.Value.NextPageToken;
        }
        while (token is not null);

        var imported = await FetchAndImportAsync(runId, project, context, ids, progress, ct);
        return imported.IsFailure ? imported.Error : null;
    }

    private async Task<Error?> RecomputeAsync(Guid runId, Project project, RunProgress progress, CancellationToken ct)
    {
        var result = await _recompute.RecomputeStaleAsync(
            project,
            async (total, token) =>
            {
                progress.Upserted = total;
                await UpdateRunAsync(runId, run => run.ReportProgress(progress.Fetched, progress.Upserted), token);
            },
            _timeProvider,
            ct);
        return result.IsFailure ? result.Error : null;
    }

    // One step: ask the tracker for a batch, save it (one transaction), tell the run how far it has come.
    private async Task<Result<HashSet<string>>> FetchAndImportAsync(
        Guid runId,
        Project project,
        ImportContext context,
        IReadOnlyList<string> ids,
        RunProgress progress,
        CancellationToken ct)
    {
        var returned = new HashSet<string>(StringComparer.Ordinal);

        foreach (var chunk in ids.Chunk(Math.Max(1, _options.Value.BatchSize)))
        {
            ct.ThrowIfCancellationRequested();

            var fetched = await context.Adapter.GetIssuesWithHistoryAsync(context.Connection, project.ExternalKey, chunk, ct);
            if (fetched.IsFailure)
            {
                return fetched.Error!;
            }

            var saved = await _importer.ImportBatchAsync(project, context, fetched.Value, _timeProvider.GetUtcNow(), ct);
            if (saved.IsFailure)
            {
                return saved.Error!;
            }

            progress.Fetched += fetched.Value.Count;
            progress.Upserted += saved.Value;
            foreach (var issue in fetched.Value)
            {
                returned.Add(issue.ExternalId);
                progress.NoteUpdate(issue.UpdatedAt);
            }

            await UpdateRunAsync(runId, run => run.ReportProgress(progress.Fetched, progress.Upserted), ct);
        }

        return returned;
    }

    private async Task<Result<Unit>> MarkDeletedAsync(Guid projectId, IReadOnlyList<string> externalIds, CancellationToken ct)
    {
        foreach (var chunk in externalIds.Chunk(Math.Max(1, _options.Value.BatchSize)))
        {
            var now = _timeProvider.GetUtcNow();
            var marked = await _unitOfWork.ExecuteAsync(
                async token =>
                {
                    foreach (var externalId in chunk)
                    {
                        if (await _issues.GetByExternalIdAsync(projectId, externalId, token) is { } issue)
                        {
                            issue.MarkDeletedInTracker(now);
                        }
                    }

                    return Result.Success(Unit.Value);
                },
                ct);
            if (marked.IsFailure)
            {
                return marked;
            }
        }

        return Result.Success(Unit.Value);
    }

    // The first import of a project that has no mapping yet: the story points of its completed issues decide how they map to a
    // complexity. The issues were saved without complexity (there was no mapping), so they are recomputed right away.
    // Plan 14, stage E: the cluster engine does not use complexity any more; this is kept (and only this: no API changes the mapping)
    // until a migration drops the columns (docs/open-questions.md).
    private async Task<Error?> BuildComplexityMappingAsync(Project project, RunProgress progress, CancellationToken ct)
    {
        if (project.ComplexityMapping.Rules.Count > 0)
        {
            return null;
        }

        var now = _timeProvider.GetUtcNow();
        var mapping = ComplexityMappingBuilder.Build(await _queries.ListStoryPointsForComplexityAsync(project.Id, ct), now);
        if (mapping.Rules.Count == 0)
        {
            return null;
        }

        var changed = await _unitOfWork.ExecuteAsync(
            async token =>
            {
                await _projects.ReloadAsync(project, token);
                project.ChangeComplexityMapping(mapping, now);
                return Result.Success(Unit.Value);
            },
            ct);
        if (changed.IsFailure)
        {
            return changed.Error;
        }

        var recomputed = await _recompute.RecomputeStaleAsync(project, null, _timeProvider, ct);
        if (recomputed.IsFailure)
        {
            return recomputed.Error;
        }

        return null;
    }

    private async Task<Error?> SucceedAsync(Guid runId, Project project, SyncKind kind, RunProgress progress, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var finished = await _unitOfWork.ExecuteAsync(
            async token =>
            {
                // The facts of the forecasts follow the history: refreshed in the transaction that closes the run, before the index version
                // moves (plan 10, 10.3). Whatever the run did to the issues, including a recompute of their active time, is seen here.
                var refreshed = await _feedback.RefreshActualsAsync(project.Id, now, token);
                LogFeedbackRefreshed(_logger, runId, refreshed.Linked, refreshed.Filled, refreshed.Cleared);

                // A run takes a while, and a team lead may have changed the settings of the project meanwhile.
                await _projects.ReloadAsync(project, token);

                switch (kind)
                {
                    case SyncKind.Full:
                        project.CompleteFullSync(now, progress.MaxUpdatedAt);
                        project.BumpIndexVersion(now);
                        break;
                    case SyncKind.Incremental:
                        project.AdvanceSyncWatermark(progress.MaxUpdatedAt, now);
                        if (progress.Upserted > 0)
                        {
                            project.BumpIndexVersion(now);
                        }

                        break;
                    default:
                        project.BumpIndexVersion(now);
                        break;
                }

                var counts = await _queries.CountEligibilityAsync(project.Id, token);
                if (await _runs.GetAsync(runId, token) is { } run)
                {
                    run.Succeed(now, project.SyncWatermark, counts.Eligible, counts.Ineligible);
                }

                return Result.Success(Unit.Value);
            },
            ct);

        if (finished.IsSuccess)
        {
            LogRunSucceeded(_logger, runId, kind, progress.Fetched, progress.Upserted);
        }

        return finished.Error;
    }

    // Whatever changed the complexity mapping while this run was going is picked up by a run of its own.
    private async Task RequestRecomputeIfStaleAsync(Guid projectId, CancellationToken ct)
    {
        var versions = await _queries.GetVersionsAsync(projectId, ct);
        if (await _queries.CountStaleAsync(projectId, versions.ComplexityMappingVersion, ct) > 0)
        {
            await _recomputeRequester.RequestAsync(projectId, ct);
        }
    }

    private async Task FailAsync(Guid runId, Guid projectId, string errorCode, RunProgress progress, SyncKind kind)
    {
        try
        {
            var now = _timeProvider.GetUtcNow();
            var message = $"{kind.ToString().ToLowerInvariant()} run stopped after {progress.Upserted} issues";
            await UpdateRunAsync(runId, run => run.Fail(now, errorCode, message), CancellationToken.None);
            await BumpIndexIfWrittenAsync(projectId, progress);
            LogRunFailed(_logger, runId, errorCode, progress.Upserted);
        }
        catch (Exception ex)
        {
            LogRunCrashed(_logger, ex, runId);
        }
    }

    private async Task CancelAsync(Guid runId, Guid projectId, RunProgress progress)
    {
        try
        {
            await UpdateRunAsync(runId, run => run.Cancel(_timeProvider.GetUtcNow()), CancellationToken.None);
            await BumpIndexIfWrittenAsync(projectId, progress);
        }
        catch (Exception ex)
        {
            LogRunCrashed(_logger, ex, runId);
        }
    }

    // What was saved before the failure is part of the history now; the cached history must not outlive it.
    private async Task BumpIndexIfWrittenAsync(Guid projectId, RunProgress progress)
    {
        if (progress.Upserted + progress.Recomputed == 0)
        {
            return;
        }

        await _unitOfWork.ExecuteAsync(
            async token =>
            {
                if (await _projects.GetAsync(projectId, token) is { } project)
                {
                    project.BumpIndexVersion(_timeProvider.GetUtcNow());
                }

                return Result.Success(Unit.Value);
            },
            CancellationToken.None);
    }

    private async Task UpdateRunAsync(Guid runId, Action<SyncRun> change, CancellationToken ct)
        => await _unitOfWork.ExecuteAsync(
            async token =>
            {
                if (await _runs.GetAsync(runId, token) is { } run)
                {
                    change(run);
                }

                return Result.Success(Unit.Value);
            },
            ct);

    private sealed class RunProgress
    {
        public int Fetched { get; set; }

        public int Upserted { get; set; }

        public int Recomputed { get; set; }

        public DateTimeOffset? MaxUpdatedAt { get; private set; }

        public void NoteUpdate(DateTimeOffset updatedAt)
        {
            if (MaxUpdatedAt is null || updatedAt > MaxUpdatedAt)
            {
                MaxUpdatedAt = updatedAt;
            }
        }
    }

    [LoggerMessage(EventId = 310, Level = LogLevel.Warning, Message = "Sync run {SyncRunId} does not exist")]
    private static partial void LogRunMissing(ILogger logger, Guid syncRunId);

    [LoggerMessage(EventId = 311, Level = LogLevel.Information, Message = "Sync run {SyncRunId} is already {Status}; nothing to do")]
    private static partial void LogRunFinished(ILogger logger, Guid syncRunId, SyncStatus status);

    [LoggerMessage(EventId = 312, Level = LogLevel.Information, Message = "Sync run {SyncRunId} ({Kind}) of project {ProjectId} started")]
    private static partial void LogRunStarted(ILogger logger, Guid syncRunId, Guid projectId, SyncKind kind);

    [LoggerMessage(EventId = 313, Level = LogLevel.Information, Message = "Sync run {SyncRunId} ({Kind}) succeeded: {Fetched} fetched, {Upserted} written")]
    private static partial void LogRunSucceeded(ILogger logger, Guid syncRunId, SyncKind kind, int fetched, int upserted);

    [LoggerMessage(EventId = 316, Level = LogLevel.Information, Message = "Sync run {SyncRunId} refreshed the actual time of forecasts: {Linked} linked, {Filled} filled, {Cleared} cleared")]
    private static partial void LogFeedbackRefreshed(ILogger logger, Guid syncRunId, int linked, int filled, int cleared);

    [LoggerMessage(EventId = 314, Level = LogLevel.Warning, Message = "Sync run {SyncRunId} failed with {ErrorCode} after {Upserted} issues")]
    private static partial void LogRunFailed(ILogger logger, Guid syncRunId, string errorCode, int upserted);

    [LoggerMessage(EventId = 315, Level = LogLevel.Error, Message = "Sync run {SyncRunId} failed unexpectedly")]
    private static partial void LogRunCrashed(ILogger logger, Exception exception, Guid syncRunId);
}
