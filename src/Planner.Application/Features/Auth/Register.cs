using FluentValidation;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Auth;

public sealed record RegisterCommand(string Email, string Password, string DisplayName)
    : ICommand<AuthResult>, INonTransactionalCommand;

public sealed class RegisterValidator : AbstractValidator<RegisterCommand>
{
    public const int MaxEmailLength = 254;
    public const int MinPasswordLength = 10;
    public const int MaxPasswordLength = 128;
    public const int MaxDisplayNameLength = 100;

    public RegisterValidator()
    {
        RuleFor(x => x.Email)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxEmailLength).WithErrorCode("too_long")
            .EmailAddress().WithErrorCode("invalid_format");

        // A password is taken as typed (no trimming); only a completely empty one counts as missing.
        RuleFor(x => x.Password)
            .Cascade(CascadeMode.Stop)
            .Must(password => !string.IsNullOrEmpty(password)).WithErrorCode("required")
            .MinimumLength(MinPasswordLength).WithErrorCode("password_too_short")
            .MaximumLength(MaxPasswordLength).WithErrorCode("too_long");

        RuleFor(x => x.DisplayName)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode("required")
            .MaximumLength(MaxDisplayNameLength).WithErrorCode("too_long");
    }
}

public sealed class RegisterHandler : ICommandHandler<RegisterCommand, AuthResult>
{
    private readonly IOptions<AuthOptions> _options;
    private readonly IIdentityService _identity;
    private readonly ITokenService _tokens;

    public RegisterHandler(IOptions<AuthOptions> options, IIdentityService identity, ITokenService tokens)
    {
        _options = options;
        _identity = identity;
        _tokens = tokens;
    }

    public async Task<Result<AuthResult>> HandleAsync(RegisterCommand command, CancellationToken ct)
    {
        if (!_options.Value.AllowRegistration)
        {
            return Error.Forbidden("auth.registration_disabled");
        }

        var created = await _identity.CreateUserAsync(
            AuthResults.NormalizeEmail(command.Email),
            command.Password,
            command.DisplayName.Trim(),
            ct);

        return created.IsFailure
            ? created.Error!
            : await AuthResults.IssueAsync(created.Value, _tokens, ct);
    }
}
