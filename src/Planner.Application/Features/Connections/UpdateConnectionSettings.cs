using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Auditing;

namespace Planner.Application.Features.Connections;

public sealed record UpdateConnectionSettingsCommand(Guid ConnectionId, bool? AllowIssueCreation) : ICommand<ConnectionDto>;

public sealed class UpdateConnectionSettingsValidator : AbstractValidator<UpdateConnectionSettingsCommand>
{
    public UpdateConnectionSettingsValidator()
    {
        RuleFor(x => x.AllowIssueCreation).NotNull().WithErrorCode("required");
    }
}

/// <summary>
/// What the owner allows Planner to do with a connection (plan 15): at present, whether it may create issues. Only the owner can change
/// it. A change is written to the audit log (not to the journal of a project: a connection belongs to its owner); sending the value that is
/// stored already changes and records nothing. Switching on needs a tracker that can create issues; switching off is always possible.
/// </summary>
public sealed class UpdateConnectionSettingsHandler : ICommandHandler<UpdateConnectionSettingsCommand, ConnectionDto>
{
    private readonly ICurrentUser _currentUser;
    private readonly ITrackerConnectionRepository _connections;
    private readonly ITrackerAdapterFactory _adapters;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _timeProvider;

    public UpdateConnectionSettingsHandler(
        ICurrentUser currentUser,
        ITrackerConnectionRepository connections,
        ITrackerAdapterFactory adapters,
        IAuditLog audit,
        TimeProvider timeProvider)
    {
        _currentUser = currentUser;
        _connections = connections;
        _adapters = adapters;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ConnectionDto>> HandleAsync(UpdateConnectionSettingsCommand command, CancellationToken ct)
    {
        var owned = await ConnectionAccess.GetOwnedAsync(_currentUser, _connections, command.ConnectionId, ct);
        if (owned.IsFailure)
        {
            return owned.Error!;
        }

        var connection = owned.Value;
        var canCreate = _adapters.Get(connection.Type)?.Capabilities.CanCreateIssues == true;
        var allow = command.AllowIssueCreation!.Value;
        if (allow && !canCreate)
        {
            return TrackerErrors.Unsupported();
        }

        if (connection.SetIssueCreation(allow, _timeProvider.GetUtcNow()))
        {
            _audit.Record(new AuditRecord(
                allow ? AuditActions.ConnectionIssueCreationEnabled : AuditActions.ConnectionIssueCreationDisabled,
                ProjectId: null,
                "connection",
                connection.Id.ToString()));
        }

        return ConnectionDto.From(connection, canCreate);
    }
}
