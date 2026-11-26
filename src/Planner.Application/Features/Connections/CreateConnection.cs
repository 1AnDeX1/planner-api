using FluentValidation;
using FluentValidation.Results;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;

namespace Planner.Application.Features.Connections;

/// <summary>
/// The tracker type and authentication mode are nullable so that a missing value is reported as <c>required</c>
/// instead of silently becoming the first enum member.
/// </summary>
public sealed record CreateConnectionCommand(
    TrackerType? TrackerType,
    string? DisplayName,
    string? BaseUrl,
    AuthMode? AuthMode,
    CredentialsInput? Credentials) : ICommand<ConnectionDto>;

public sealed class CreateConnectionValidator : AbstractValidator<CreateConnectionCommand>
{
    public const int MaxDisplayNameLength = TrackerConnection.MaxDisplayNameLength;
    public const int MaxBaseUrlLength = 2048;

    public CreateConnectionValidator(ConnectionUrlPolicy urlPolicy, ITrackerAdapterFactory adapters)
    {
        RuleFor(x => x.TrackerType)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithErrorCode("required")
            .IsInEnum().WithErrorCode("invalid_format");

        RuleFor(x => x.DisplayName)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxDisplayNameLength).WithErrorCode("too_long");

        RuleFor(x => x.BaseUrl)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxBaseUrlLength).WithErrorCode("too_long");

        RuleFor(x => x.AuthMode)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithErrorCode("required")
            .IsInEnum().WithErrorCode("invalid_format");

        // Address and availability depend on the configuration of the deployment.
        RuleFor(x => x)
            .Custom((command, context) =>
            {
                if (command.TrackerType is not { } type || !Enum.IsDefined(type))
                {
                    return;
                }

                if (!adapters.IsAvailable(type))
                {
                    Add(context, ConnectionUrlPolicy.TrackerTypeField, "not_available");
                }

                if (!string.IsNullOrWhiteSpace(command.BaseUrl) && command.BaseUrl.Length <= MaxBaseUrlLength)
                {
                    foreach (var violation in urlPolicy.Check(type, command.BaseUrl))
                    {
                        Add(context, violation.Field, violation.Code);
                    }
                }

                if (command.AuthMode is { } mode && Enum.IsDefined(mode) && !AuthModeFits(type, mode))
                {
                    Add(context, "authMode", "unsupported_auth_mode");
                }
            });

        When(x => x.AuthMode == AuthMode.ApiToken, () =>
        {
            RuleFor(x => x.Credentials).NotNull().WithErrorCode("required");
            RuleFor(x => x.Credentials!).SetValidator(new CredentialsInputValidator()).When(x => x.Credentials is not null);
        });
    }

    // Only the token flow is implemented; "none" exists for the demo tracker alone.
    private static bool AuthModeFits(TrackerType type, AuthMode mode)
        => mode == AuthMode.ApiToken || (mode == AuthMode.None && type == TrackerType.Fake);

    private static void Add(ValidationContext<CreateConnectionCommand> context, string field, string code)
        => context.AddFailure(new ValidationFailure(field, code) { ErrorCode = code });
}

public sealed class CreateConnectionHandler : ICommandHandler<CreateConnectionCommand, ConnectionDto>
{
    public const string DuplicateCode = "connection.duplicate";

    private readonly ICurrentUser _currentUser;
    private readonly ITrackerAdapterFactory _adapters;
    private readonly ITrackerConnectionRepository _connections;
    private readonly ISecretProtector _protector;
    private readonly TimeProvider _timeProvider;

    public CreateConnectionHandler(
        ICurrentUser currentUser,
        ITrackerAdapterFactory adapters,
        ITrackerConnectionRepository connections,
        ISecretProtector protector,
        TimeProvider timeProvider)
    {
        _currentUser = currentUser;
        _adapters = adapters;
        _connections = connections;
        _protector = protector;
        _timeProvider = timeProvider;
    }

    public async Task<Result<ConnectionDto>> HandleAsync(CreateConnectionCommand command, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } ownerId)
        {
            return Error.Unauthorized(ConnectionAccess.UnauthorizedCode);
        }

        var type = command.TrackerType!.Value;
        var authMode = command.AuthMode!.Value;

        var adapter = _adapters.Get(type);
        if (adapter is null)
        {
            return Error.Validation("validation.failed", new Dictionary<string, string[]> { [ConnectionUrlPolicy.TrackerTypeField] = ["not_available"] });
        }

        var baseUrl = TrackerConnection.NormalizeBaseUrl(command.BaseUrl!);
        if (await _connections.ExistsAsync(ownerId, type, baseUrl, ct))
        {
            return Error.Conflict(DuplicateCode);
        }

        // The tracker is asked first: a connection that does not work is never stored.
        var credentials = ConnectionCredentialsCodec.FromInput(authMode, command.Credentials);
        var check = await adapter.TestConnectionAsync(new ConnectionInfo(type, baseUrl, null, credentials), ct);
        if (check.IsFailure)
        {
            return check.Error!;
        }

        var now = _timeProvider.GetUtcNow();
        var connection = TrackerConnection.Create(
            ownerId,
            type,
            command.DisplayName!,
            baseUrl,
            authMode,
            _protector.Protect(ConnectionCredentialsCodec.Serialize(credentials)),
            check.Value.ExternalTenantId,
            now);
        connection.MarkChecked(now);

        _connections.Add(connection);
        return ConnectionDto.From(connection, adapter.Capabilities.CanCreateIssues);
    }
}
