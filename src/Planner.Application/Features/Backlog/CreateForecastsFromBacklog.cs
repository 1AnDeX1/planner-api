using FluentValidation;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Forecasting.Model;

namespace Planner.Application.Features.Backlog;

/// <summary>Forecasts of several open issues at once (plan 17): one switch "I am confident in the task" for all of them.</summary>
public sealed record CreateForecastsFromBacklogCommand(Guid ProjectId, IReadOnlyList<string?>? ExternalKeys, bool ConfidentInTask = false)
    : ICommand<BacklogBatchDto>, INonTransactionalCommand;

/// <summary>One answer for each key that was sent, in the order sent. What succeeded stays, whatever happened to the others.</summary>
public sealed record BacklogBatchDto(IReadOnlyList<BacklogBatchItemDto> Items);

/// <summary>Either a forecast (<c>ForecastId</c>, its status, whether it is linked to the key) or an error.</summary>
public sealed record BacklogBatchItemDto(
    string ExternalKey,
    Guid? ForecastId,
    ForecastStatus? ForecastStatus,
    bool Reused,
    bool Linked,
    BacklogItemErrorDto? Error);

/// <summary>The code (and for a bad key the field errors) the single request would have answered with.</summary>
public sealed record BacklogItemErrorDto(string Code, IReadOnlyDictionary<string, string[]>? Errors);

public sealed class CreateForecastsFromBacklogValidator : AbstractValidator<CreateForecastsFromBacklogCommand>
{
    public const int MaxKeys = 30;

    public CreateForecastsFromBacklogValidator()
    {
        RuleFor(x => x.ExternalKeys)
            .Cascade(CascadeMode.Stop)
            .Must(keys => keys is { Count: > 0 }).WithErrorCode("required")
            .Must(keys => keys!.Count <= MaxKeys).WithErrorCode("too_many");
    }
}

public sealed class CreateForecastsFromBacklogHandler : ICommandHandler<CreateForecastsFromBacklogCommand, BacklogBatchDto>
{
    // After one of these the tracker is not asked again in the same request: it would answer the same, or make the request wait for each key.
    private static readonly string[] StoppingCodes =
        [TrackerErrors.CredentialsRejectedCode, TrackerErrors.RateLimitedCode, TrackerErrors.UnavailableCode];

    private readonly IProjectAccess _access;
    private readonly ProjectTrackerResolver _tracker;
    private readonly BacklogForecaster _forecaster;

    public CreateForecastsFromBacklogHandler(IProjectAccess access, ProjectTrackerResolver tracker, BacklogForecaster forecaster)
    {
        _access = access;
        _tracker = tracker;
        _forecaster = forecaster;
    }

    public async Task<Result<BacklogBatchDto>> HandleAsync(CreateForecastsFromBacklogCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var tracker = await _tracker.ResolveBacklogAsync(command.ProjectId, ct);
        if (tracker.IsFailure)
        {
            return tracker.Error!;
        }

        var items = new List<BacklogBatchItemDto>(command.ExternalKeys!.Count);
        Error? trackerFailure = null;

        foreach (var sent in command.ExternalKeys)
        {
            if (!IssueKeys.TryNormalize(sent, out var key))
            {
                var shown = BacklogTracker.Clip(sent?.Trim() ?? string.Empty, LinkForecastValidator.MaxKeyLength);
                items.Add(Failed(shown, KeyError(string.IsNullOrWhiteSpace(sent) ? "required" : "invalid_format")));
                continue;
            }

            if (!string.Equals(IssueKeys.ProjectPrefix(key), tracker.Value.ProjectKey, StringComparison.OrdinalIgnoreCase))
            {
                items.Add(Failed(key, KeyError("wrong_project")));
                continue;
            }

            var made = await _forecaster.ForecastAsync(
                command.ProjectId, member.Value.UserId, tracker.Value, key, command.ConfidentInTask, trackerFailure, ct);
            if (made.IsFailure)
            {
                if (StoppingCodes.Contains(made.Error!.Code))
                {
                    trackerFailure = made.Error;
                }

                items.Add(Failed(key, made.Error));
                continue;
            }

            var prediction = made.Value.Prediction;
            items.Add(new BacklogBatchItemDto(
                key, prediction.Id, prediction.Status, made.Value.Reused, prediction.LinkedExternalKey is not null, Error: null));
        }

        return new BacklogBatchDto(items);
    }

    private static Error KeyError(string code)
        => Error.Validation("validation.failed", new Dictionary<string, string[]> { ["externalKey"] = [code] });

    private static BacklogBatchItemDto Failed(string key, Error error)
        => new(key, null, null, Reused: false, Linked: false, new BacklogItemErrorDto(error.Code, error.FieldErrors));
}
