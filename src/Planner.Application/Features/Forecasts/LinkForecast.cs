using System.Text.RegularExpressions;
using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Domain.Auditing;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>Links a forecast to the issue of the tracker it was made for, so that its real time can be compared with it.</summary>
/// <param name="IssueKey">For example <c>DEMO-672</c>; the case and the spaces around do not matter. The prefix must be the key of the project.</param>
/// <remarks>
/// Not transactional on purpose: the tracker may be asked, and no database transaction should wait for the network. The handler runs
/// the write in a unit of work of its own.
/// </remarks>
public sealed record LinkForecastCommand(Guid ProjectId, Guid ForecastId, string? IssueKey) : ICommand<ForecastDto>, INonTransactionalCommand;

public sealed partial class LinkForecastValidator : AbstractValidator<LinkForecastCommand>
{
    public const int MaxKeyLength = 100;

    public LinkForecastValidator()
    {
        RuleFor(x => x.IssueKey)
            .Cascade(CascadeMode.Stop)
            .Must(key => !string.IsNullOrWhiteSpace(key)).WithErrorCode("required")
            .Must(key => IssueKeys.TryNormalize(key, out _)).WithErrorCode("invalid_format");
    }

    [GeneratedRegex(@"^[A-Z][A-Z0-9_]*-\d+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    internal static partial Regex KeyPattern();
}

/// <summary>The one place that decides what a valid issue key looks like.</summary>
internal static class IssueKeys
{
    public static bool TryNormalize(string? key, out string normalized)
    {
        normalized = key?.Trim().ToUpperInvariant() ?? string.Empty;
        return normalized.Length is > 0 and <= LinkForecastValidator.MaxKeyLength && LinkForecastValidator.KeyPattern().IsMatch(normalized);
    }

    /// <summary>The part before the number: the key of the project the issue belongs to.</summary>
    public static string ProjectPrefix(string normalizedKey) => normalizedKey[..normalizedKey.LastIndexOf('-')];
}

/// <summary>
/// Links the author's forecast to an issue. An issue the history has is linked by its id, whatever its state; one it does not have is
/// looked up in the tracker (a failure there is the answer and nothing is saved), and only its key is stored until an import brings it. When the
/// issue is already completed and usable its active time becomes the actual time at once. Only the author can do it, and only while
/// the forecast has no actual time.
/// </summary>
public sealed class LinkForecastHandler : ICommandHandler<LinkForecastCommand, ForecastDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IPredictionRepository _predictions;
    private readonly IIssueQueries _issues;
    private readonly ProjectTrackerResolver _tracker;
    private readonly ForecastDtoMapper _mapper;
    private readonly IAuditLog _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public LinkForecastHandler(
        IProjectAccess access,
        IProjectQueries projects,
        IPredictionRepository predictions,
        IIssueQueries issues,
        ProjectTrackerResolver tracker,
        ForecastDtoMapper mapper,
        IAuditLog audit,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _access = access;
        _projects = projects;
        _predictions = predictions;
        _issues = issues;
        _tracker = tracker;
        _mapper = mapper;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ForecastDto>> HandleAsync(LinkForecastCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        // The validator has accepted the key already.
        IssueKeys.TryNormalize(command.IssueKey, out var key);

        var project = await _projects.GetDetailsAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        if (!string.Equals(IssueKeys.ProjectPrefix(key), project.ExternalKey, StringComparison.OrdinalIgnoreCase))
        {
            return FieldError("wrong_project");
        }

        var current = await _predictions.GetOwnedAsync(command.ProjectId, command.ForecastId, member.Value.UserId, track: false, ct);
        if (current is null)
        {
            return Error.NotFound(ForecastErrors.NotFoundCode);
        }

        if (current.ActualEffortMinutes is not null)
        {
            return Error.Conflict(ForecastErrors.AlreadyResolvedCode);
        }

        var stored = await _issues.FindByKeyAsync(command.ProjectId, key, ct);
        if (stored is null)
        {
            var failure = await AskTrackerAsync(command.ProjectId, project.ExternalKey, key, ct);
            if (failure is not null)
            {
                return failure;
            }
        }

        var result = await _unitOfWork.ExecuteAsync(token => WriteAsync(command, member.Value.UserId, key, stored, token), ct);
        return result.Error is { Code: CommonErrors.ConcurrencyConflictCode }
            ? Error.Conflict(ForecastErrors.ConcurrentUpdateCode)
            : result;
    }

    // Null: the tracker knows the issue. Otherwise the answer to give.
    private async Task<Error?> AskTrackerAsync(Guid projectId, string projectKey, string key, CancellationToken ct)
    {
        var resolved = await _tracker.ResolveAsync(projectId, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var found = await resolved.Value.Adapter.GetIssueByKeyAsync(resolved.Value.Connection, projectKey, key, ct);
        if (found.IsFailure)
        {
            return found.Error;
        }

        return found.Value is null ? FieldError("not_found") : null;
    }

    private async Task<Result<ForecastDto>> WriteAsync(LinkForecastCommand command, Guid userId, string key, IssueLinkTarget? stored, CancellationToken ct)
    {
        var prediction = await _predictions.GetOwnedAsync(command.ProjectId, command.ForecastId, userId, track: true, ct);
        if (prediction is null)
        {
            return Error.NotFound(ForecastErrors.NotFoundCode);
        }

        if (prediction.ActualEffortMinutes is not null)
        {
            return Error.Conflict(ForecastErrors.AlreadyResolvedCode);
        }

        var now = Prediction.ToStoredPrecision(_timeProvider.GetUtcNow());
        prediction.LinkTo(key, stored?.Id, now);
        if (stored?.ActualMinutes is { } minutes)
        {
            prediction.ApplyActual(minutes, now);
        }

        // The key and whether the fact is in. Never the text of the forecast.
        _audit.Record(new AuditRecord(
            AuditActions.PredictionLinked,
            command.ProjectId,
            "prediction",
            prediction.Id.ToString(),
            new Dictionary<string, object?>
            {
                ["issueKey"] = key,
                ["resolved"] = prediction.ActualEffortMinutes is not null,
            }));

        return await _mapper.MapAsync(prediction, ct);
    }

    private static Error FieldError(string code)
        => Error.Validation("validation.failed", new Dictionary<string, string[]> { ["issueKey"] = [code] });
}

public sealed record UnlinkForecastCommand(Guid ProjectId, Guid ForecastId) : ICommand<ForecastDto>, INonTransactionalCommand;

/// <summary>
/// Takes the link away. Refused once the forecast has an actual time (the fact belongs to the link). A forecast that is not linked is
/// returned as it is.
/// </summary>
public sealed class UnlinkForecastHandler : ICommandHandler<UnlinkForecastCommand, ForecastDto>
{
    private readonly IProjectAccess _access;
    private readonly IPredictionRepository _predictions;
    private readonly ForecastDtoMapper _mapper;
    private readonly IAuditLog _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public UnlinkForecastHandler(
        IProjectAccess access,
        IPredictionRepository predictions,
        ForecastDtoMapper mapper,
        IAuditLog audit,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _access = access;
        _predictions = predictions;
        _mapper = mapper;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ForecastDto>> HandleAsync(UnlinkForecastCommand command, CancellationToken ct)
    {
        var result = await _unitOfWork.ExecuteAsync(token => UnlinkAsync(command, token), ct);
        return result.Error is { Code: CommonErrors.ConcurrencyConflictCode }
            ? Error.Conflict(ForecastErrors.ConcurrentUpdateCode)
            : result;
    }

    private async Task<Result<ForecastDto>> UnlinkAsync(UnlinkForecastCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        var prediction = await _predictions.GetOwnedAsync(command.ProjectId, command.ForecastId, member.Value.UserId, track: true, ct);
        if (prediction is null)
        {
            return Error.NotFound(ForecastErrors.NotFoundCode);
        }

        if (prediction.ActualEffortMinutes is not null)
        {
            return Error.Conflict(ForecastErrors.AlreadyResolvedCode);
        }

        if (prediction.LinkedExternalKey is { } key)
        {
            prediction.Unlink(Prediction.ToStoredPrecision(_timeProvider.GetUtcNow()));
            _audit.Record(new AuditRecord(
                AuditActions.PredictionUnlinked,
                command.ProjectId,
                "prediction",
                prediction.Id.ToString(),
                new Dictionary<string, object?> { ["issueKey"] = key }));
        }

        return await _mapper.MapAsync(prediction, ct);
    }
}
