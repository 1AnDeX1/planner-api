using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.Features.Auth;

public sealed record AuthUser(Guid Id, string DisplayName);

/// <summary>
/// Result of a successful sign-in. The refresh token is carried here only so that the host can put it into a cookie:
/// it must never be serialized into a response body.
/// </summary>
public sealed record AuthResult(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    AuthUser User,
    string RefreshToken,
    DateTimeOffset RefreshExpiresAt);

internal static class AuthResults
{
    /// <summary>Lower-case, trimmed: the form in which emails are looked up.</summary>
    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public static async Task<AuthResult> IssueAsync(UserInfo user, ITokenService tokens, CancellationToken ct)
    {
        var access = tokens.CreateAccessToken(user);
        var refresh = await tokens.IssueRefreshTokenAsync(user.Id, ct);
        return new AuthResult(
            access.Value,
            access.ExpiresAt,
            new AuthUser(user.Id, user.DisplayName),
            refresh.RawValue,
            refresh.ExpiresAt);
    }
}
