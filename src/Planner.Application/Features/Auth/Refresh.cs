using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Auth;

/// <summary>The raw refresh token (from the cookie); null when the cookie is absent.</summary>
public sealed record RefreshCommand(string? RefreshToken)
    : ICommand<AuthResult>, INonTransactionalCommand;

public sealed class RefreshHandler(IIdentityService identity, ITokenService tokens) : ICommandHandler<RefreshCommand, AuthResult>
{
    public const string InvalidTokenCode = "auth.invalid_refresh_token";

    public async Task<Result<AuthResult>> HandleAsync(RefreshCommand command, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(command.RefreshToken))
        {
            return Error.Unauthorized(InvalidTokenCode);
        }

        var rotated = await tokens.RotateRefreshTokenAsync(command.RefreshToken, ct);
        if (rotated.IsFailure)
        {
            return rotated.Error!;
        }

        var user = await identity.FindByIdAsync(rotated.Value.UserId, ct);
        if (user is not { IsActive: true })
        {
            // The account was disabled or removed after the token was issued: do not leave a live token behind.
            await tokens.RevokeRefreshTokenAsync(rotated.Value.NewRawValue, ct);
            return Error.Unauthorized(InvalidTokenCode);
        }

        var access = tokens.CreateAccessToken(user);
        return new AuthResult(
            access.Value,
            access.ExpiresAt,
            new AuthUser(user.Id, user.DisplayName),
            rotated.Value.NewRawValue,
            rotated.Value.ExpiresAt);
    }
}
