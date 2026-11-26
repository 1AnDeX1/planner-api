using FluentValidation;
using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;

namespace Planner.Application.Features.Forecasts;

/// <summary>Creates an issue in the tracker from a forecast and links the forecast to it (plan 15, UC-10).</summary>
/// <param name="Summary">Null: the title of the forecast.</param>
/// <param name="Description">Null: the description of the forecast; empty: no description.</param>
/// <param name="IssueTypeName">Null: the type of the forecast.</param>
/// <param name="IncludeEstimate">Whether the user's own estimate goes to the tracker. Nothing of it leaves Planner otherwise.</param>
/// <param name="IncludeForecastRange">Whether the range of the forecast is written at the end of the description.</param>
/// <remarks>
/// Not transactional on purpose: the tracker is asked, and no database transaction should wait for the network. The handler runs the write
/// in a unit of work of its own, after the tracker has answered.
/// </remarks>
public sealed record CreateTrackerIssueCommand(
    Guid ProjectId,
    Guid ForecastId,
    string? Summary,
    string? Description,
    string? IssueTypeName,
    bool IncludeEstimate,
    bool IncludeForecastRange) : ICommand<CreatedTrackerIssueDto>, INonTransactionalCommand
{
    // The texts of an issue stay out of every log line that prints the command (as in CreateIssueRequest).
    public override string ToString() => $"{nameof(CreateTrackerIssueCommand)} {{ ProjectId = {ProjectId}, ForecastId = {ForecastId} }}";
}

/// <summary>The issue that was created, the forecast as it is now (linked), and what had to be left out or changed.</summary>
/// <param name="Url">Null when the tracker has no page to show (the demo tracker).</param>
/// <param name="EstimateSkipped">True when the estimate was asked for and is not in the issue: the forecast has none, or the tracker refused the field.</param>
public sealed record CreatedTrackerIssueDto(
    string Key,
    string? Url,
    ForecastDto Forecast,
    IReadOnlyList<string> SkippedComponents,
    IReadOnlyList<string> SanitizedLabels,
    bool EstimateSkipped);

public sealed class CreateTrackerIssueValidator : AbstractValidator<CreateTrackerIssueCommand>
{
    public CreateTrackerIssueValidator()
    {
        RuleFor(x => x.Summary)
            .Cascade(CascadeMode.Stop)
            .Must(summary => TrackerIssueText.NormalizeSummary(summary!).Length > 0).WithErrorCode("required")
            .Must(summary => TrackerIssueText.NormalizeSummary(summary!).Length <= TrackerIssueText.MaxSummaryLength).WithErrorCode("too_long")
            .When(x => x.Summary is not null);

        RuleFor(x => x.Description).MaximumLength(TrackerIssueText.MaxDescriptionLength).WithErrorCode("too_long");

        RuleFor(x => x.IssueTypeName)
            .Cascade(CascadeMode.Stop)
            .Must(type => !string.IsNullOrWhiteSpace(type)).WithErrorCode("required")
            .MaximumLength(CreateForecastValidator.MaxIssueTypeLength).WithErrorCode("too_long")
            .When(x => x.IssueTypeName is not null);
    }
}

/// <summary>
/// Order of the checks: member of the project; no creation of the caller runs for this forecast; the forecast is the caller's own; it is
/// not a refusal; it is not linked; the owner of the connection allows the creation; the tracker can create. Then the tracker is asked,
/// and only after it has said yes is the forecast linked (<see cref="LinkSource.Created"/>) and the action recorded. One request at a time
/// per forecast: a second one is refused at once (<see cref="ForecastIssueGate"/>).
/// <para>When the issue exists and the link cannot be saved, the answer is <c>forecast.issue_created_not_linked</c> with the key, which is
/// also logged: the user links it by hand. Asking again would create a second issue.</para>
/// </summary>
public sealed partial class CreateTrackerIssueHandler : ICommandHandler<CreateTrackerIssueCommand, CreatedTrackerIssueDto>
{
    private readonly IProjectAccess _access;
    private readonly IProjectQueries _projects;
    private readonly IPredictionRepository _predictions;
    private readonly IIssueQueries _issues;
    private readonly ITrackerConnectionRepository _connections;
    private readonly ITrackerAdapterFactory _adapters;
    private readonly ITrackerIssueCreatorFactory _creators;
    private readonly IConnectionInfoFactory _infos;
    private readonly ForecastIssueGate _gate;
    private readonly ForecastDtoMapper _mapper;
    private readonly IAuditLog _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CreateTrackerIssueHandler> _logger;

    public CreateTrackerIssueHandler(
        IProjectAccess access,
        IProjectQueries projects,
        IPredictionRepository predictions,
        IIssueQueries issues,
        ITrackerConnectionRepository connections,
        ITrackerAdapterFactory adapters,
        ITrackerIssueCreatorFactory creators,
        IConnectionInfoFactory infos,
        ForecastIssueGate gate,
        ForecastDtoMapper mapper,
        IAuditLog audit,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        ILogger<CreateTrackerIssueHandler> logger)
    {
        _access = access;
        _projects = projects;
        _predictions = predictions;
        _issues = issues;
        _connections = connections;
        _adapters = adapters;
        _creators = creators;
        _infos = infos;
        _gate = gate;
        _mapper = mapper;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<Result<CreatedTrackerIssueDto>> HandleAsync(CreateTrackerIssueCommand command, CancellationToken ct)
    {
        var member = await _access.RequireMemberAsync(command.ProjectId, ct);
        if (member.IsFailure)
        {
            return member.Error!;
        }

        // Held until the link is saved. A second request does not wait: it is refused, whatever the first one ends with, and only a new
        // request made after that may reach the tracker again. The forecast is read inside, so a link saved before is seen.
        using var slot = _gate.TryEnter(command.ForecastId, member.Value.UserId);
        if (slot is null)
        {
            return Error.Conflict(ForecastErrors.CreationInProgressCode);
        }

        var prediction = await _predictions.GetOwnedAsync(command.ProjectId, command.ForecastId, member.Value.UserId, track: false, ct);
        if (prediction is null)
        {
            return Error.NotFound(ForecastErrors.NotFoundCode);
        }

        if (prediction.Status != ForecastStatus.Ok)
        {
            return Error.Conflict(ForecastErrors.RefusedCode);
        }

        if (prediction.LinkedExternalKey is not null)
        {
            return Error.Conflict(ForecastErrors.AlreadyLinkedCode);
        }

        var project = await _projects.GetDetailsAsync(command.ProjectId, ct);
        if (project is null)
        {
            return Error.NotFound("project.not_found");
        }

        var connection = await _connections.GetAsync(project.ConnectionId, ct);
        if (connection is null)
        {
            return TrackerErrors.Unavailable();
        }

        if (!connection.AllowIssueCreation)
        {
            return TrackerErrors.IssueCreationDisabled();
        }

        var adapter = _adapters.Get(connection.Type);
        if (adapter is null)
        {
            return TrackerErrors.Unavailable();
        }

        var creator = adapter.Capabilities.CanCreateIssues ? _creators.Get(connection.Type) : null;
        if (creator is null)
        {
            return TrackerErrors.Unsupported();
        }

        // A title may be longer than a summary of a tracker: the user then chooses the words, nothing is cut silently.
        var summary = TrackerIssueText.NormalizeSummary(command.Summary ?? prediction.Title);
        if (summary.Length > TrackerIssueText.MaxSummaryLength)
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["summary"] = ["too_long"] });
        }

        var info = _infos.Create(connection);
        if (info.IsFailure)
        {
            return info.Error!;
        }

        var created = await creator.CreateIssueAsync(info.Value, Request(command, prediction, project.ExternalKey, summary), ct);
        if (created.IsFailure)
        {
            return created.Error!;
        }

        return await LinkAsync(command, member.Value.UserId, created.Value, prediction.UserEstimateMinutes);
    }

    // Everything of the forecast that leaves Planner is decided here.
    private static CreateIssueRequest Request(CreateTrackerIssueCommand command, Prediction prediction, string projectKey, string summary)
    {
        var description = command.Description ?? prediction.Description;
        if (command.IncludeForecastRange
            && prediction is { P15Minutes: { } p15, P50Minutes: { } p50, P85Minutes: { } p85 })
        {
            description = TrackerIssueText.AppendParagraph(description, TrackerIssueText.RangeLine(p15, p50, p85));
        }

        return new CreateIssueRequest(
            projectKey,
            summary,
            string.IsNullOrWhiteSpace(description) ? null : description,
            command.IssueTypeName?.Trim() ?? prediction.IssueType ?? string.Empty,
            prediction.Components,
            prediction.Labels,
            command.IncludeEstimate ? prediction.UserEstimateMinutes : null);
    }

    // The issue exists now, so nothing here is cancelled with the request: a client that went away must not leave the forecast unlinked.
    private async Task<Result<CreatedTrackerIssueDto>> LinkAsync(
        CreateTrackerIssueCommand command, Guid userId, CreatedIssue created, int? userEstimate)
    {
        var key = created.Key.Trim().ToUpperInvariant();
        try
        {
            var linked = await _unitOfWork.ExecuteAsync(token => WriteAsync(command, userId, key, token), CancellationToken.None);
            if (linked.IsSuccess)
            {
                return new CreatedTrackerIssueDto(
                    key,
                    created.Url?.ToString(),
                    linked.Value,
                    created.SkippedComponents,
                    created.SanitizedLabels,
                    command.IncludeEstimate && (userEstimate is null || created.EstimateSkipped));
            }

            LogNotLinked(_logger, key, command.ForecastId, linked.Error!.Code);
        }
        catch (Exception ex)
        {
            // The type only: the message of a database error may quote the values of the row.
            LogNotLinked(_logger, key, command.ForecastId, ex.GetType().Name);
        }

        return Error.Conflict(ForecastErrors.IssueCreatedNotLinkedCode).With(ProblemExtensionNames.IssueKey, key);
    }

    private async Task<Result<ForecastDto>> WriteAsync(CreateTrackerIssueCommand command, Guid userId, string key, CancellationToken ct)
    {
        var stored = await _issues.FindByKeyAsync(command.ProjectId, key, ct);

        var prediction = await _predictions.GetOwnedAsync(command.ProjectId, command.ForecastId, userId, track: true, ct);
        if (prediction is null)
        {
            return Error.NotFound(ForecastErrors.NotFoundCode);
        }

        // The gate does not cover a link made by hand while the tracker was busy; that link is the author's and stays.
        if (prediction.LinkedExternalKey is not null)
        {
            return Error.Conflict(ForecastErrors.AlreadyLinkedCode);
        }

        var now = Prediction.ToStoredPrecision(_timeProvider.GetUtcNow());
        prediction.LinkTo(key, stored?.Id, now, LinkSource.Created);
        if (stored?.ActualMinutes is { } minutes)
        {
            prediction.ApplyActual(minutes, now);
        }

        // The key only: nothing of the forecast or of the issue.
        _audit.Record(new AuditRecord(
            AuditActions.ForecastIssueCreated,
            command.ProjectId,
            "prediction",
            prediction.Id.ToString(),
            new Dictionary<string, object?> { ["issueKey"] = key }));

        return await _mapper.MapAsync(prediction, ct);
    }

    [LoggerMessage(
        EventId = 320,
        Level = LogLevel.Error,
        Message = "The issue {IssueKey} was created in the tracker but forecast {ForecastId} was not linked to it ({Reason}); link it by hand")]
    private static partial void LogNotLinked(ILogger logger, string issueKey, Guid forecastId, string reason);
}
