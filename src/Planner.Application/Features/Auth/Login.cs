using FluentValidation;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Auth;

public sealed record LoginCommand(string Email, string Password)
    : ICommand<AuthResult>, INonTransactionalCommand;

public sealed class LoginValidator : AbstractValidator<LoginCommand>
{
    public LoginValidator()
    {
        RuleFor(x => x.Email).NotEmpty().WithErrorCode("required");
        RuleFor(x => x.Password).Must(password => !string.IsNullOrEmpty(password)).WithErrorCode("required");
    }
}

public sealed class LoginHandler : ICommandHandler<LoginCommand, AuthResult>
{
    private readonly IIdentityService _identity;
    private readonly ITokenService _tokens;

    public LoginHandler(IIdentityService identity, ITokenService tokens)
    {
        _identity = identity;
        _tokens = tokens;
    }

    public async Task<Result<AuthResult>> HandleAsync(LoginCommand command, CancellationToken ct)
    {
        var checkedUser = await _identity.CheckPasswordAsync(AuthResults.NormalizeEmail(command.Email), command.Password, ct);

        return checkedUser.IsFailure
            ? checkedUser.Error!
            : await AuthResults.IssueAsync(checkedUser.Value, _tokens, ct);
    }
}
