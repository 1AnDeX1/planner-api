using FluentValidation;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <param name="Reason"><c>otherTechnology</c>, <c>anomaly</c>, <c>tooOld</c> or <c>other</c> (camelCase only); may be left out.</param>
/// <param name="Note">Private to the author: never written to the audit log. At most 500 characters.</param>
public sealed record ExcludedAnalogInput(Guid IssueId, string? Reason, string? Note);

/// <param name="Hint"><c>less</c>, <c>normal</c> or <c>more</c>.</param>
public sealed record WeightHintInput(Guid IssueId, string? Hint);

/// <summary>
/// The <b>complete</b> state of the user's actions on a forecast: a missing list is an empty one, a missing estimate means "no estimate".
/// </summary>
public sealed record RecalculateForecastCommand(
    Guid ProjectId,
    Guid ForecastId,
    IReadOnlyList<ExcludedAnalogInput>? Excluded,
    IReadOnlyList<WeightHintInput>? WeightHints,
    IReadOnlyList<Guid>? Forced,
    int? UserEstimateMinutes) : ICommand<ForecastDto>, INonTransactionalCommand;

public sealed class RecalculateForecastValidator : AbstractValidator<RecalculateForecastCommand>
{
    public const int MaxItems = 200;
    public const int MaxNoteLength = 500;

    public RecalculateForecastValidator()
    {
        RuleFor(x => x.Excluded).Must(items => items is null || items.Count <= MaxItems).WithErrorCode("too_many");
        RuleFor(x => x.Excluded).Must(items => NoDuplicates(items?.Select(item => item?.IssueId))).WithErrorCode("duplicate");
        RuleFor(x => x.Excluded)
            .Must(items => items is null || items.All(item => item is not null && (item.Reason is null || ForecastSupport.TryParseReason(item.Reason, out _))))
            .WithErrorCode("invalid");
        RuleFor(x => x.Excluded)
            .Must(items => items is null || items.All(item => item?.Note is null || item.Note.Length <= MaxNoteLength))
            .WithErrorCode("too_long");

        RuleFor(x => x.WeightHints).Must(items => items is null || items.Count <= MaxItems).WithErrorCode("too_many");
        RuleFor(x => x.WeightHints).Must(items => NoDuplicates(items?.Select(item => item?.IssueId))).WithErrorCode("duplicate");
        RuleFor(x => x.WeightHints)
            .Must(items => items is null || items.All(item => item is not null && ForecastSupport.TryParseHint(item.Hint, out _)))
            .WithErrorCode("invalid");

        RuleFor(x => x.Forced).Must(items => items is null || items.Count <= MaxItems).WithErrorCode("too_many");
        RuleFor(x => x.Forced).Must(items => NoDuplicates(items?.Select(id => (Guid?)id))).WithErrorCode("duplicate");

        RuleFor(x => x.UserEstimateMinutes).InclusiveBetween(1, CreateForecastValidator.MaxEstimateMinutes).WithErrorCode("out_of_range");
    }

    private static bool NoDuplicates(IEnumerable<Guid?>? ids)
    {
        if (ids is null)
        {
            return true;
        }

        var seen = new HashSet<Guid?>();
        return ids.All(seen.Add);
    }
}

/// <summary>
/// Calculates the forecast again from the user's actions. It uses the <b>stored</b> moment of the forecast and the <b>stored</b> parameters
/// with the <b>current</b> history, so that the difference between two revisions comes from what the user did and from the history, not from
/// a team lead changing the parameters. Only the author can do it. The command is marked <see cref="INonTransactionalCommand"/> because the handler
/// runs the unit of work itself: that is how a concurrent change of the same forecast is answered with the forecast's own code
/// (<c>forecast.concurrent_update</c>) and not the general one.
/// </summary>
public sealed class RecalculateForecastHandler(
    IProjectAccess access,
    IPredictionRepository predictions,
    IHistoryProvider history,
    IForecastEngine engine,
    ForecastDtoMapper mapper,
    IAuditLog audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider) : ICommandHandler<RecalculateForecastCommand, ForecastDto>
{
    /// <summary>The audit records of one call: the analog records are cut so that, with <c>prediction.recalculated</c>, there are at most this many.</summary>
    public const int MaxAuditRecords = 50;

    public async Task<Result<ForecastDto>> HandleAsync(RecalculateForecastCommand command, CancellationToken ct)
    {
        var result = await unitOfWork.ExecuteAsync(token => RecalculateAsync(command, token), ct);

        return result.Error is { Code: CommonErrors.ConcurrencyConflictCode }
            ? Error.Conflict(ForecastErrors.ConcurrentUpdateCode)
            : result;
    }

    private async Task<Result<ForecastDto>> RecalculateAsync(RecalculateForecastCommand command, CancellationToken ct)
    {
        var member = await access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        // A forecast of somebody else (a team lead included) is as good as none.
        var prediction = await predictions.GetOwnedAsync(command.ProjectId, command.ForecastId, member.Value.UserId, track: true, ct);
        if (prediction is null)
        {
            return Error.NotFound(ForecastErrors.NotFoundCode);
        }

        var snapshot = await history.GetAsync(command.ProjectId, ct);

        // What can count: an issue of the current history that was completed before the forecast's own moment.
        bool InPool(Guid id) => snapshot.Find(id) is { } issue && issue.CompletedAt < prediction.AsOf;

        var forcedError = CheckForced(command.Forced ?? [], snapshot, prediction.AsOf);
        if (forcedError is not null)
        {
            return forcedError;
        }

        // Unknown ids (for example of issues deleted since) are ignored without a word.
        var excluded = (command.Excluded ?? []).Where(item => InPool(item.IssueId)).ToList();
        var hints = (command.WeightHints ?? []).Where(item => InPool(item.IssueId)).ToList();
        var forced = (command.Forced ?? []).ToHashSet();

        var excludedIds = excluded.Select(item => item.IssueId).ToHashSet();
        var hintById = hints.ToDictionary(
            item => item.IssueId,
            item => ForecastSupport.TryParseHint(item.Hint, out var hint) ? hint : WeightHint.Normal);

        var input = prediction.ToInput() with { UserEstimateMinutes = command.UserEstimateMinutes };
        var forecast = engine.Run(ForecastSupport.RequestFor(input, prediction.AsOf, excludedIds, hintById, forced), snapshot, prediction.Parameters);

        var exclusions = excluded.ToDictionary(
            item => item.IssueId,
            item => new ExclusionInfo(ForecastSupport.TryParseReason(item.Reason, out var reason) ? reason : null, item.Note));

        // The state before, read from the rows that the recalculation replaces.
        var before = PriorState.From(prediction);
        var previousP50 = prediction.P50Minutes;

        prediction.Recalculate(input, snapshot.IndexVersion, forecast, exclusions, Prediction.ToStoredPrecision(timeProvider.GetUtcNow()));
        await predictions.ReplaceAnalogsAsync(prediction.Id, prediction.Analogs, ct);

        RecordAudit(prediction, command.ProjectId, before, excluded, hintById, forced, previousP50);

        return await mapper.MapAsync(prediction, ct);
    }

    private static Error? CheckForced(IReadOnlyList<Guid> forced, HistorySnapshot snapshot, DateTimeOffset asOf)
    {
        var codes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var id in forced)
        {
            if (snapshot.Find(id) is not { } issue)
            {
                codes.Add("not_found");
            }
            else if (issue.CompletedAt >= asOf)
            {
                // No peeking into the future of a forecast, not even by asking for an issue by name.
                codes.Add("completed_after_as_of");
            }
        }

        return codes.Count == 0
            ? null
            : Error.Validation("validation.failed", new Dictionary<string, string[]> { ["forced"] = [.. codes] });
    }

    private void RecordAudit(
        Prediction prediction,
        Guid projectId,
        PriorState before,
        IReadOnlyList<ExcludedAnalogInput> excluded,
        IReadOnlyDictionary<Guid, WeightHint> hints,
        IReadOnlySet<Guid> forced,
        int? previousP50)
    {
        var target = prediction.Id.ToString();
        var records = new List<AuditRecord>();

        void Add(string action, Guid analogId, Dictionary<string, object?> details)
        {
            details["analogIssueId"] = analogId;
            records.Add(new AuditRecord(action, projectId, "prediction", target, details));
        }

        var nowExcluded = excluded.ToDictionary(item => item.IssueId);
        foreach (var item in excluded.OrderBy(item => item.IssueId).Where(item => !before.Excluded.Contains(item.IssueId)))
        {
            // The reason is a code; the note is private to the author and stays out.
            Add(AuditActions.AnalogExcluded, item.IssueId, new Dictionary<string, object?>
            {
                ["reason"] = ForecastSupport.TryParseReason(item.Reason, out var reason) ? ForecastSupport.Camel(reason) : null,
            });
        }

        foreach (var id in before.Excluded.Order().Where(id => !nowExcluded.ContainsKey(id)))
        {
            Add(AuditActions.AnalogIncluded, id, []);
        }

        foreach (var id in before.Hints.Keys.Union(hints.Keys).Order())
        {
            var from = before.Hints.GetValueOrDefault(id, WeightHint.Normal);
            var to = hints.GetValueOrDefault(id, WeightHint.Normal);
            if (from != to)
            {
                Add(AuditActions.AnalogHintChanged, id, new Dictionary<string, object?>
                {
                    ["from"] = ForecastSupport.Camel(from),
                    ["to"] = ForecastSupport.Camel(to),
                });
            }
        }

        foreach (var id in forced.Order().Where(id => !before.Forced.Contains(id)))
        {
            Add(AuditActions.AnalogAddedManually, id, []);
        }

        var recalculated = new Dictionary<string, object?>
        {
            ["revision"] = prediction.Revision,
            ["before"] = new Dictionary<string, object?> { ["p50Minutes"] = previousP50 },
            ["after"] = new Dictionary<string, object?> { ["p50Minutes"] = prediction.P50Minutes },
        };
        if (prediction.AbstainReason is { } reasonOfRefusal)
        {
            recalculated["abstainReason"] = ForecastSupport.Camel(reasonOfRefusal);
        }

        // The summary of the call always gets in; a flood of analog records does not push it out.
        foreach (var record in records.Take(MaxAuditRecords - 1))
        {
            audit.Record(record);
        }

        audit.Record(new AuditRecord(AuditActions.PredictionRecalculated, projectId, "prediction", target, recalculated));
    }

    /// <summary>What the user's actions were before this call, as the stored rows say.</summary>
    private sealed record PriorState(
        IReadOnlySet<Guid> Excluded,
        IReadOnlyDictionary<Guid, WeightHint> Hints,
        IReadOnlySet<Guid> Forced)
    {
        public static PriorState From(Prediction prediction)
        {
            var rows = prediction.Analogs.Where(row => row.Kind == AnalogKind.Analog).ToArray();
            return new PriorState(
                rows.Where(row => row.ExcludedByUser).Select(row => row.AnalogIssueId).ToHashSet(),
                rows.Where(row => row.WeightHint != WeightHint.Normal).ToDictionary(row => row.AnalogIssueId, row => row.WeightHint),
                rows.Where(row => row.AddedManually).Select(row => row.AnalogIssueId).ToHashSet());
        }
    }
}
