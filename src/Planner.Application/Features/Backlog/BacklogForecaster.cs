using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Backlog;

/// <summary>The forecast of an issue of the backlog; <c>Reused</c> when the user already had it.</summary>
public sealed record BacklogForecast(Prediction Prediction, bool Reused);

/// <summary>
/// Makes the forecast of one open issue (plan 17), for a single request and for each key of a batch. The user's own forecast that is already
/// linked to the key and has no actual time is returned as it is. Otherwise the issue is read from the tracker (nothing the client says about
/// it is used), forecast as the form does it, and linked (<see cref="LinkSource.Backlog"/>) unless the forecast is a refusal.
/// <para>Not to be called inside a transaction: the tracker is asked, and the forecast and its link are written in a unit of work of their own.</para>
/// </summary>
public sealed class BacklogForecaster
{
    private readonly ForecastFactory _forecasts;
    private readonly IPredictionRepository _predictions;
    private readonly IIssueQueries _issues;
    private readonly BacklogForecastGate _gate;
    private readonly IAuditLog _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public BacklogForecaster(
        ForecastFactory forecasts,
        IPredictionRepository predictions,
        IIssueQueries issues,
        BacklogForecastGate gate,
        IAuditLog audit,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _forecasts = forecasts;
        _predictions = predictions;
        _issues = issues;
        _gate = gate;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    /// <param name="key">The normalized key of an issue of this project; the caller has checked the access to the project.</param>
    /// <param name="trackerFailure">
    /// A failure the tracker has already answered with in this request: it is the answer for a key that would need the tracker again, so that
    /// a batch does not keep asking a tracker that is down or refuses.
    /// </param>
    public async Task<Result<BacklogForecast>> ForecastAsync(
        Guid projectId, Guid userId, ProjectTracker tracker, string key, bool confidentInTask, Error? trackerFailure, CancellationToken ct)
    {
        using var held = await _gate.EnterAsync(projectId, userId, key, ct);

        var linked = await _predictions.ListOwnedLinkedAsync(projectId, userId, key, ct);
        if (linked.FirstOrDefault(item => item.ActualEffortMinutes is null) is { } waiting
            && await _predictions.GetOwnedAsync(projectId, waiting.Id, userId, track: false, ct) is { } existing)
        {
            return new BacklogForecast(existing, Reused: true);
        }

        // The user's forecast of this issue has its actual time already: the issue is resolved.
        if (linked.Any(item => item.ActualEffortMinutes is not null))
        {
            return Error.Conflict(ForecastErrors.AlreadyResolvedCode);
        }

        if (trackerFailure is not null)
        {
            return trackerFailure;
        }

        var found = await tracker.Adapter.GetIssueByKeyAsync(tracker.Connection, tracker.ProjectKey, key, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        if (found.Value is not { } issue)
        {
            return Error.NotFound(BacklogErrors.IssueNotFoundInTrackerCode);
        }

        // A done issue may be part of the history by now: forecasting it would compare it with itself.
        if (issue.IsDone)
        {
            return Error.Conflict(ForecastErrors.AlreadyResolvedCode);
        }

        var prepared = await _forecasts.PrepareAsync(projectId, userId, Draft(issue, confidentInTask), ct);
        var saved = await _unitOfWork.ExecuteAsync(token => WriteAsync(prepared, key, token), ct);

        return saved.Error is { Code: CommonErrors.ConcurrencyConflictCode }
            ? Error.Conflict(ForecastErrors.ConcurrentUpdateCode)
            : saved;
    }

    // What the form would have had: the current fields of the issue, cut to the limits of the form; the estimate of the tracker is "my estimate".
    private static ForecastDraft Draft(TrackerIssue issue, bool confidentInTask)
    {
        var title = string.IsNullOrWhiteSpace(issue.Summary) ? issue.Key : issue.Summary.Trim();

        return new ForecastDraft(
            BacklogTracker.Clip(title, CreateForecastValidator.MaxTitleLength),
            BacklogTracker.Clip(issue.DescriptionPlain, CreateForecastValidator.MaxDescriptionLength),
            BacklogTracker.Clip(issue.IssueType, CreateForecastValidator.MaxIssueTypeLength),
            Items(issue.Components),
            Items(issue.Labels),
            issue.OriginalEstimateMinutes is >= 1 and <= CreateForecastValidator.MaxEstimateMinutes ? issue.OriginalEstimateMinutes : null,
            confidentInTask);
    }

    private static IReadOnlyList<string> Items(IEnumerable<string> items)
        => [.. items.Take(CreateForecastValidator.MaxItems).Select(item => BacklogTracker.Clip(item, CreateForecastValidator.MaxItemLength))];

    private async Task<Result<BacklogForecast>> WriteAsync(PreparedForecast prepared, string key, CancellationToken ct)
    {
        var prediction = prepared.Prediction;
        _forecasts.Save(prepared);

        if (prediction.Status == ForecastStatus.Ok)
        {
            // The issue is open in the tracker: whatever the history may still say about it, it gives no actual time here.
            var stored = await _issues.FindByKeyAsync(prediction.ProjectId, key, ct);
            prediction.LinkTo(key, stored?.Id, prediction.CreatedAt, LinkSource.Backlog);

            _audit.Record(new AuditRecord(
                AuditActions.PredictionLinked,
                prediction.ProjectId,
                "prediction",
                prediction.Id.ToString(),
                new Dictionary<string, object?>
                {
                    ["issueKey"] = key,
                    ["resolved"] = false,
                    ["source"] = ForecastSupport.Camel(LinkSource.Backlog),
                }));
        }

        return new BacklogForecast(prediction, Reused: false);
    }
}
