namespace Planner.WebApi.Contracts.Auth;

/// <summary>Body of <c>POST /auth/register</c>.</summary>
public sealed record RegisterRequest(string Email, string Password, string DisplayName);

/// <summary>Body of <c>POST /auth/login</c>.</summary>
public sealed record LoginRequest(string Email, string Password);

public sealed record AuthUserResponse(Guid Id, string DisplayName);

/// <summary>
/// Response of register, login and refresh. The refresh token is never part of it: it is set as the HttpOnly cookie <c>planner_rt</c>.
/// </summary>
public sealed record AuthResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAt, AuthUserResponse User)
{
    public const string BearerTokenType = "Bearer";
}
