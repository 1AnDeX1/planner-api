using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Auth;

/// <summary>The raw refresh token (from the cookie); may be null.</summary>
public sealed record LogoutCommand(string? RefreshToken)
    : ICommand<Unit>, INonTransactionalCommand;

/// <summary>Always succeeds: signing out must not fail because the token is already gone.</summary>
public sealed class LogoutHandler : ICommandHandler<LogoutCommand, Unit>
{
    private readonly ITokenService _tokens;

    public LogoutHandler(ITokenService tokens)
    {
        _tokens = tokens;
    }

    public async Task<Result<Unit>> HandleAsync(LogoutCommand command, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(command.RefreshToken))
        {
            await _tokens.RevokeRefreshTokenAsync(command.RefreshToken, ct);
        }

        return Unit.Value;
    }
}
