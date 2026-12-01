using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>A new issue to forecast, as it was described (by the form, or by the tracker for the backlog), before normalization.</summary>
public sealed record ForecastDraft(
    string Title,
    string? Description,
    string? IssueType,
    IReadOnlyList<string>? Components,
    IReadOnlyList<string>? Labels,
    int? UserEstimateMinutes,
    bool ConfidentInTask)
{
    // The texts of an issue stay out of every log line.
    public override string ToString() => $"{nameof(ForecastDraft)} {{ ConfidentInTask = {ConfidentInTask} }}";
}

/// <summary>A forecast that has been calculated and not saved yet.</summary>
public sealed record PreparedForecast(Prediction Prediction, ForecastResult Result);

/// <summary>
/// The one way a forecast is made, whatever describes the new issue: the current history and the project's parameters, then the forecast with
/// its analogs and its entry in the audit log (which gets the outcome and never the text of the issue). Callers have checked the access.
/// </summary>
public sealed class ForecastFactory
{
    private readonly IProjectQueries _projects;
    private readonly IHistoryProvider _history;
    private readonly ForecastCalculator _calculator;
    private readonly IPredictionRepository _predictions;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _timeProvider;

    public ForecastFactory(
        IProjectQueries projects,
        IHistoryProvider history,
        ForecastCalculator calculator,
        IPredictionRepository predictions,
        IAuditLog audit,
        TimeProvider timeProvider)
    {
        _projects = projects;
        _history = history;
        _calculator = calculator;
        _predictions = predictions;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    /// <summary>Calculates the forecast of the draft. Writes nothing.</summary>
    public async Task<PreparedForecast> PrepareAsync(Guid projectId, Guid authorUserId, ForecastDraft draft, CancellationToken ct)
    {
        var input = new PredictionInput(
            draft.Title.Trim(),
            string.IsNullOrWhiteSpace(draft.Description) ? null : draft.Description,
            FeatureNormalizer.NormalizeType(draft.IssueType),
            ForecastSupport.Sorted(FeatureNormalizer.NormalizeSet(draft.Components)),
            ForecastSupport.Sorted(FeatureNormalizer.NormalizeSet(draft.Labels)),
            draft.UserEstimateMinutes);

        var now = Prediction.ToStoredPrecision(_timeProvider.GetUtcNow());
        var parameters = await _projects.GetForecastParametersAsync(projectId, ct);
        var variant = draft.ConfidentInTask ? FeatureVariant.Final : FeatureVariant.Creation;

        // The model of the variant: its own vocabulary, idf and clusters (plan 20); the history of the final variant is complete by construction.
        var snapshot = await _history.GetAsync(projectId, variant, ct);

        var result = await _calculator.CalculateAsync(
            snapshot,
            input,
            parameters,
            now,
            excluded: new HashSet<Guid>(),
            forced: new HashSet<Guid>(),
            storedConcepts: null,
            mayAskTheService: true,
            storedFallback: null,
            ct);

        var prediction = Prediction.Create(
            projectId,
            authorUserId,
            input,
            parameters,
            snapshot.IndexVersion,
            now,
            result,
            UserActions.None,
            now,
            variant);

        return new PreparedForecast(prediction, result);
    }

    /// <summary>Adds the forecast and its audit entry to the running unit of work.</summary>
    public void Save(PreparedForecast forecast)
    {
        _predictions.Add(forecast.Prediction);

        _audit.Record(new AuditRecord(
            AuditActions.PredictionCreated,
            forecast.Prediction.ProjectId,
            "prediction",
            forecast.Prediction.Id.ToString(),
            Details(forecast.Result)));
    }

    // The outcome only: never the title, the description or the input (the domain refuses such keys).
    private static Dictionary<string, object?> Details(ForecastResult result)
    {
        var details = new Dictionary<string, object?>
        {
            ["status"] = ForecastSupport.Camel(result.Status),
            ["engine"] = result.Engine,
        };

        if (result.Status == ForecastStatus.Ok)
        {
            details["p50Minutes"] = result.P50Minutes;
        }
        else
        {
            details["abstainReason"] = ForecastSupport.Camel(result.AbstainReason!.Value);
        }

        return details;
    }
}
