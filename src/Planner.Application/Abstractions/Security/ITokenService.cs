using Planner.Application.Common;

namespace Planner.Application.Abstractions.Security;

public sealed record AccessToken(string Value, DateTimeOffset ExpiresAt);

public sealed record IssuedRefreshToken(string RawValue, DateTimeOffset ExpiresAt);

public sealed record RotatedRefreshToken(Guid UserId, string NewRawValue, DateTimeOffset ExpiresAt);

/// <summary>Access tokens (JWT) and rotating refresh tokens. Only a hash of a refresh token is ever stored.</summary>
public interface ITokenService
{
    AccessToken CreateAccessToken(UserInfo user);

    Task<IssuedRefreshToken> IssueRefreshTokenAsync(Guid userId, CancellationToken ct);

    /// <summary>
    /// Exchanges a valid refresh token for a new one (the old one is revoked). Unknown, expired or already used tokens give
    /// <c>auth.invalid_refresh_token</c>; reuse outside the grace window revokes every active token of the user.
    /// </summary>
    Task<Result<RotatedRefreshToken>> RotateRefreshTokenAsync(string rawValue, CancellationToken ct);

    Task RevokeRefreshTokenAsync(string rawValue, CancellationToken ct);
}
