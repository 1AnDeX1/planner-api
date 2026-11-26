using Planner.Application.Abstractions.Forecasting;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Forecasts;

/// <summary>
/// Makes a forecast: picks the model of the space the text is compared in, gets the concepts of the new task when that space is
/// <c>claude</c>, and runs the engine. The spaces are never mixed: the model and the request are always in the same one, and when
/// <c>claude</c> cannot be used the whole forecast is made by words, with the reason in the result.
/// </summary>
public sealed class ForecastCalculator
{
    private readonly IForecastModelProvider _models;
    private readonly IForecastEngine _engine;
    private readonly ITextConceptExtractor _concepts;

    public ForecastCalculator(IForecastModelProvider models, IForecastEngine engine, ITextConceptExtractor concepts)
    {
        _models = models;
        _engine = engine;
        _concepts = concepts;
    }

    /// <param name="storedConcepts">The concepts kept with a forecast that is calculated again: they are used, and the service is not asked.</param>
    /// <param name="mayAskTheService">False when recalculating: a failed first attempt is not repeated behind the user's back.</param>
    /// <param name="storedFallback">The reason a forecast that is calculated again fell back to words the first time, if it did.</param>
    public async Task<ForecastResult> CalculateAsync(
        HistorySnapshot history,
        PredictionInput input,
        ForecastParameters parameters,
        DateTimeOffset asOf,
        IReadOnlySet<Guid> excluded,
        IReadOnlySet<Guid> forced,
        IReadOnlyList<string>? storedConcepts,
        bool mayAskTheService,
        TextFallbackReason? storedFallback,
        CancellationToken ct)
    {
        if (parameters.TextMode != TextMode.Claude)
        {
            var wordsModel = await _models.GetAsync(history, parameters, TextMode.Words, asOf, ct);
            return Run(wordsModel, input, parameters, asOf, excluded, forced, null, null);
        }

        var claudeModel = await _models.GetAsync(history, parameters, TextMode.Claude, asOf, ct);
        if (claudeModel.TextModeUsed == TextMode.Words)
        {
            // Not enough of the history has its concepts yet: the model itself fell back to words, and so does the forecast.
            return Run(claudeModel, input, parameters, asOf, excluded, forced, null, null);
        }

        var concepts = storedConcepts is { Count: > 0 } ? storedConcepts : null;
        TextFallbackReason? fallback = null;
        if (concepts is null)
        {
            if (mayAskTheService)
            {
                (concepts, fallback) = await AskAsync(input, ct);
            }
            else
            {
                fallback = storedFallback ?? TextFallbackReason.ApiUnavailable;
            }
        }

        if (concepts is not null)
        {
            return Run(claudeModel, input, parameters, asOf, excluded, forced, concepts, null);
        }

        var fallbackModel = await _models.GetAsync(history, parameters, TextMode.Words, asOf, ct);
        return Run(fallbackModel, input, parameters, asOf, excluded, forced, null, fallback);
    }

    private ForecastResult Run(
        ClusterModel model,
        PredictionInput input,
        ForecastParameters parameters,
        DateTimeOffset asOf,
        IReadOnlySet<Guid> excluded,
        IReadOnlySet<Guid> forced,
        IReadOnlyList<string>? concepts,
        TextFallbackReason? fallback)
    {
        var request = ForecastSupport.RequestFor(input, asOf, excluded, forced, concepts);
        var result = _engine.Run(request, model, parameters);
        return fallback is null ? result : result with { TextFallback = fallback };
    }

    private async Task<(IReadOnlyList<string>? Concepts, TextFallbackReason? Fallback)> AskAsync(PredictionInput input, CancellationToken ct)
    {
        if (!_concepts.IsConfigured)
        {
            return (null, TextFallbackReason.NoKey);
        }

        var answer = await _concepts.ExtractAsync([new ConceptSource("new", input.Title, input.Description)], ct);
        if (answer.Failure is { } failure)
        {
            return (null, failure switch
            {
                ConceptFailure.NoKey => TextFallbackReason.NoKey,
                ConceptFailure.InvalidResponse => TextFallbackReason.InvalidResponse,
                _ => TextFallbackReason.ApiUnavailable,
            });
        }

        return answer.Concepts.TryGetValue("new", out var concepts) && concepts.Count > 0
            ? (concepts, null)
            : (null, TextFallbackReason.InvalidResponse);
    }
}
