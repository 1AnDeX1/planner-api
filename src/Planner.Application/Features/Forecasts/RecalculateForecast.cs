using FluentValidation;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <param name="Reason"><c>otherTechnology</c>, <c>anomaly</c>, <c>tooOld</c> or <c>other</c> (camelCase only); may be left out.</param>
/// <param name="Note">
/// Private to the author: never written to the audit log. At most 500 characters. For an issue that is excluded already: null keeps the stored
/// note, an empty text removes it.
/// </param>
public sealed record ExcludedAnalogInput(Guid IssueId, string? Reason, string? Note);

/// <summary>
/// What changes in the user's actions on a forecast. A part that is not sent keeps what the forecast has stored; a part that is sent replaces
/// it as a whole, and an empty list (or null) clears it. A null estimate that is sent means "no estimate".
/// </summary>
public sealed record RecalculateForecastCommand(
    Guid ProjectId,
    Guid ForecastId,
    Optional<IReadOnlyList<ExcludedAnalogInput>?> Excluded = default,
    Optional<IReadOnlyList<Guid>?> Forced = default,
    Optional<int?> UserEstimateMinutes = default) : ICommand<ForecastDto>, INonTransactionalCommand;

public sealed class RecalculateForecastValidator : AbstractValidator<RecalculateForecastCommand>
{
    public const int MaxItems = 200;
    public const int MaxNoteLength = 500;

    public RecalculateForecastValidator()
    {
        // A part that was not sent has no value and passes: the stored state was validated when it was sent.
        RuleFor(x => x.Excluded).Must(sent => sent.Value is not { } items || items.Count <= MaxItems).WithErrorCode("too_many");
        RuleFor(x => x.Excluded).Must(sent => NoDuplicates(sent.Value?.Select(item => item?.IssueId))).WithErrorCode("duplicate");
        RuleFor(x => x.Excluded)
            .Must(sent => sent.Value is not { } items || items.All(item => item is not null && (item.Reason is null || ForecastSupport.TryParseReason(item.Reason, out _))))
            .WithErrorCode("invalid");
        RuleFor(x => x.Excluded)
            .Must(sent => sent.Value is not { } items || items.All(item => item?.Note is null || item.Note.Length <= MaxNoteLength))
            .WithErrorCode("too_long");

        RuleFor(x => x.Forced).Must(sent => sent.Value is not { } items || items.Count <= MaxItems).WithErrorCode("too_many");
        RuleFor(x => x.Forced).Must(sent => NoDuplicates(sent.Value?.Select(id => (Guid?)id))).WithErrorCode("duplicate");

        RuleFor(x => x.UserEstimateMinutes)
            .Must(sent => sent.Value is not { } minutes || minutes is >= 1 and <= CreateForecastValidator.MaxEstimateMinutes)
            .WithErrorCode("out_of_range");
    }

    private static bool NoDuplicates(IEnumerable<Guid?>? ids)
    {
        if (ids is null)
        {
            return true;
        }

        // A null element is not an id: it is reported as invalid, not as a duplicate of another null.
        var seen = new HashSet<Guid?>();
        return ids.Where(id => id is not null).All(seen.Add);
    }
}

/// <summary>
/// Calculates the forecast again from the user's actions: those stored with the forecast, changed by what the request sends
/// (<see cref="Prediction.UserActions"/>, ADR 0019); the new state is stored whatever the result is, a refusal included. It uses the
/// <b>stored</b> moment of the forecast and the <b>stored</b> parameters with the <b>current</b> history, so that the difference between two
/// revisions comes from what the user did and from the history, not from a team lead changing the parameters. Only the author can do it. The command is marked <see cref="INonTransactionalCommand"/> because the handler
/// runs the unit of work itself: that is how a concurrent change of the same forecast is answered with the forecast's own code
/// (<c>forecast.concurrent_update</c>) and not the general one.
/// </summary>
public sealed class RecalculateForecastHandler : ICommandHandler<RecalculateForecastCommand, ForecastDto>
{
    /// <summary>The audit records of one call: the analog records are cut so that, with <c>prediction.recalculated</c>, there are at most this many.</summary>
    public const int MaxAuditRecords = 50;

    private readonly IProjectAccess _access;
    private readonly IPredictionRepository _predictions;
    private readonly IHistoryProvider _history;
    private readonly ForecastCalculator _calculator;
    private readonly ForecastDtoMapper _mapper;
    private readonly IAuditLog _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public RecalculateForecastHandler(
        IProjectAccess access,
        IPredictionRepository predictions,
        IHistoryProvider history,
        ForecastCalculator calculator,
        ForecastDtoMapper mapper,
        IAuditLog audit,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _access = access;
        _predictions = predictions;
        _history = history;
        _calculator = calculator;
        _mapper = mapper;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ForecastDto>> HandleAsync(RecalculateForecastCommand command, CancellationToken ct)
    {
        var result = await _unitOfWork.ExecuteAsync(token => RecalculateAsync(command, token), ct);

        return result.Error is { Code: CommonErrors.ConcurrencyConflictCode }
            ? Error.Conflict(ForecastErrors.ConcurrentUpdateCode)
            : result;
    }

    private async Task<Result<ForecastDto>> RecalculateAsync(RecalculateForecastCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        // A forecast of somebody else (a team lead included) is as good as none.
        var prediction = await _predictions.GetOwnedAsync(command.ProjectId, command.ForecastId, member.Value.UserId, track: true, ct);
        if (prediction is null)
        {
            return Error.NotFound(ForecastErrors.NotFoundCode);
        }

        // The variant of the features is part of the snapshot of the forecast: a recalculation keeps it (plan 20).
        var snapshot = await _history.GetAsync(command.ProjectId, prediction.FeatureVariant, ct);

        // What can count: an issue of the current history that was completed before the forecast's own moment.
        bool InPool(Guid id) => snapshot.Find(id) is { } issue && issue.CompletedAt < prediction.AsOf;

        // An added issue that the request names must count; one that is only stored and no longer can is dropped (below).
        if (command.Forced.IsSet)
        {
            var forcedError = CheckForced(command.Forced.Value ?? [], snapshot, prediction.AsOf);
            if (forcedError is not null)
            {
                return forcedError;
            }
        }

        var before = prediction.UserActions;

        var excluded = command.Excluded.IsSet
            ? Replace(before.Excluded, command.Excluded.Value ?? [], InPool)
            : before.Excluded;
        var forced = command.Forced.IsSet
            ? command.Forced.Value ?? []
            : [.. before.Forced.Where(InPool)];
        Guid[] skipped = command.Forced.IsSet ? [] : [.. before.Forced.Where(id => !InPool(id)).Order()];
        var actions = new UserActions(excluded, forced);

        // The concepts kept with the forecast are used again, and the service is not asked a second time.
        var input = prediction.ToInput() with { UserEstimateMinutes = command.UserEstimateMinutes.Or(prediction.UserEstimateMinutes) };
        var forecast = await _calculator.CalculateAsync(
            snapshot,
            input,
            prediction.Parameters,
            prediction.AsOf,
            actions.Excluded.Select(item => item.IssueId).ToHashSet(),
            actions.Forced.ToHashSet(),
            prediction.Concepts,
            mayAskTheService: false,
            prediction.TextFallback,
            ct);

        var previousP50 = prediction.P50Minutes;

        prediction.Recalculate(input, snapshot.IndexVersion, forecast, actions, Prediction.ToStoredPrecision(_timeProvider.GetUtcNow()));
        await _predictions.ReplaceAnalogsAsync(prediction.Id, prediction.Analogs, ct);

        RecordAudit(prediction, command.ProjectId, before, skipped, previousP50);

        return await _mapper.MapAsync(prediction, ct);
    }

    // The exclusions a request sends, in place of the stored ones. Unknown ids (for example of issues deleted since) are ignored without a
    // word; an id that is excluded already is not unknown, so sending the stored state back never loses a part of it.
    private static List<UserExclusion> Replace(
        IReadOnlyList<UserExclusion> stored,
        IReadOnlyList<ExcludedAnalogInput> sent,
        Func<Guid, bool> inPool)
    {
        var known = stored.ToDictionary(item => item.IssueId);
        return
        [
            .. sent
                .Where(item => known.ContainsKey(item.IssueId) || inPool(item.IssueId))
                .Select(item => new UserExclusion(
                    item.IssueId,
                    ForecastSupport.TryParseReason(item.Reason, out var reason) ? reason : null,
                    UserExclusion.NoteAfter(item.Note, known.GetValueOrDefault(item.IssueId)?.Note))),
        ];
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
        UserActions before,
        Guid[] skippedForced,
        int? previousP50)
    {
        var target = prediction.Id.ToString();
        var records = new List<AuditRecord>();

        void Add(string action, Guid analogId, Dictionary<string, object?> details)
        {
            details["analogIssueId"] = analogId;
            records.Add(new AuditRecord(action, projectId, "prediction", target, details));
        }

        var now = prediction.UserActions;
        var excludedBefore = before.Excluded.Select(item => item.IssueId).ToHashSet();
        var excludedNow = now.Excluded.Select(item => item.IssueId).ToHashSet();
        foreach (var item in now.Excluded.OrderBy(item => item.IssueId).Where(item => !excludedBefore.Contains(item.IssueId)))
        {
            // The reason is a code; the note is private to the author and stays out.
            Add(AuditActions.AnalogExcluded, item.IssueId, new Dictionary<string, object?>
            {
                ["reason"] = item.Reason is { } reason ? ForecastSupport.Camel(reason) : null,
            });
        }

        foreach (var id in excludedBefore.Order().Where(id => !excludedNow.Contains(id)))
        {
            Add(AuditActions.AnalogIncluded, id, []);
        }

        foreach (var id in now.Forced.Order().Where(id => !before.Forced.Contains(id)))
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

        // Added issues that were stored and can no longer count have left the state without anybody asking: the log says which.
        if (skippedForced.Length > 0)
        {
            recalculated["skippedForcedIssueIds"] = skippedForced;
        }

        // The summary of the call always gets in; a flood of analog records does not push it out.
        foreach (var record in records.Take(MaxAuditRecords - 1))
        {
            _audit.Record(record);
        }

        _audit.Record(new AuditRecord(AuditActions.PredictionRecalculated, projectId, "prediction", target, recalculated));
    }
}
