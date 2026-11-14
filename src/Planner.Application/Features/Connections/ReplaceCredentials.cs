using FluentValidation;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;

namespace Planner.Application.Features.Connections;

public sealed record ReplaceCredentialsCommand(Guid ConnectionId, CredentialsInput? Credentials) : ICommand<ConnectionDto>;

public sealed class ReplaceCredentialsValidator : AbstractValidator<ReplaceCredentialsCommand>
{
    public ReplaceCredentialsValidator()
    {
        RuleFor(x => x.Credentials).NotNull().WithErrorCode("required");
        RuleFor(x => x.Credentials!).SetValidator(new CredentialsInputValidator()).When(x => x.Credentials is not null);
    }
}

public sealed class ReplaceCredentialsHandler(
    ICurrentUser currentUser,
    ITrackerConnectionRepository connections,
    ITrackerAdapterFactory adapters,
    IConnectionInfoFactory infos,
    ISecretProtector protector,
    TimeProvider timeProvider) : ICommandHandler<ReplaceCredentialsCommand, ConnectionDto>
{
    public async Task<Result<ConnectionDto>> HandleAsync(ReplaceCredentialsCommand command, CancellationToken ct)
    {
        var owned = await ConnectionAccess.GetOwnedAsync(currentUser, connections, command.ConnectionId, ct);
        if (owned.IsFailure)
        {
            return owned.Error!;
        }

        var connection = owned.Value;
        if (connection.AuthMode != AuthMode.ApiToken)
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { ["credentials"] = ["not_applicable"] });
        }

        var adapter = adapters.Get(connection.Type);
        if (adapter is null)
        {
            return TrackerErrors.Unavailable();
        }

        // The new credentials are checked before they replace the old ones; on failure the old ones stay.
        var credentials = ConnectionCredentialsCodec.FromInput(connection.AuthMode, command.Credentials);
        var check = await adapter.TestConnectionAsync(infos.Create(connection, credentials), ct);
        if (check.IsFailure)
        {
            return check.Error!;
        }

        var now = timeProvider.GetUtcNow();
        connection.ReplaceCredentials(protector.Protect(ConnectionCredentialsCodec.Serialize(credentials)), now);
        connection.MarkChecked(now);

        return ConnectionDto.From(connection);
    }
}
