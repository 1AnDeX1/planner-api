using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Forecasts;

namespace Planner.Application.Features.Backlog;

/// <summary>A forecast of an open issue of the tracker, by its key (plan 17, UC-12).</summary>
/// <remarks>Not transactional on purpose: the tracker is asked, and no database transaction should wait for the network.</remarks>
public sealed record CreateForecastFromBacklogCommand(Guid ProjectId, string? ExternalKey, bool ConfidentInTask = false)
    : ICommand<BacklogForecastDto>, INonTransactionalCommand;

/// <summary>The forecast; <c>Reused</c> when the user already had it for this issue and nothing new was made.</summary>
public sealed record BacklogForecastDto(bool Reused, ForecastDto Forecast);

public sealed class CreateForecastFromBacklogValidator : AbstractValidator<CreateForecastFromBacklogCommand>
{
    public CreateForecastFromBacklogValidator()
    {
        RuleFor(x => x.ExternalKey)
            .Cascade(CascadeMode.Stop)
            .Must(key => !string.IsNullOrWhiteSpace(key)).WithErrorCode("required")
            .Must(key => IssueKeys.TryNormalize(key, out _)).WithErrorCode("invalid_format");
    }
}

public sealed class CreateForecastFromBacklogHandler : ICommandHandler<CreateForecastFromBacklogCommand, BacklogForecastDto>
{
    private readonly IProjectAccess _access;
    private readonly ProjectTrackerResolver _tracker;
    private readonly BacklogForecaster _forecaster;
    private readonly ForecastDtoMapper _mapper;

    public CreateForecastFromBacklogHandler(
        IProjectAccess access, ProjectTrackerResolver tracker, BacklogForecaster forecaster, ForecastDtoMapper mapper)
    {
        _access = access;
        _tracker = tracker;
        _forecaster = forecaster;
        _mapper = mapper;
    }

    public async Task<Result<BacklogForecastDto>> HandleAsync(CreateForecastFromBacklogCommand command, CancellationToken ct)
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

        // The validator has accepted the key already.
        IssueKeys.TryNormalize(command.ExternalKey, out var key);
        if (!string.Equals(IssueKeys.ProjectPrefix(key), tracker.Value.ProjectKey, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["externalKey"] = ["wrong_project"] });
        }

        var made = await _forecaster.ForecastAsync(
            command.ProjectId, member.Value.UserId, tracker.Value, key, command.ConfidentInTask, trackerFailure: null, ct);
        if (made.IsFailure)
        {
            return made.Error!;
        }

        return new BacklogForecastDto(made.Value.Reused, await _mapper.MapAsync(made.Value.Prediction, ct));
    }
}
