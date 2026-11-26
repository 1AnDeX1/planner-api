using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Application.Common;
using Planner.Application.Features.Auth;
using Planner.WebApi.Auth;
using Planner.WebApi.Contracts.Auth;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>Sign-up, sign-in, session refresh and sign-out. Anonymous: they are how a session starts.</summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicies.Auth)]
[Route("auth")]
public sealed class AuthController : ApiControllerBase
{
    private readonly RefreshCookie _refreshCookie;

    public AuthController(RefreshCookie refreshCookie)
    {
        _refreshCookie = refreshCookie;
    }

    [HttpPost("register", Name = "register")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Register(
        [FromBody] RegisterRequest request,
        [FromServices] ICommandHandler<RegisterCommand, AuthResult> handler,
        CancellationToken ct)
    {
        var result = await handler.HandleAsync(new RegisterCommand(request.Email, request.Password, request.DisplayName), ct);
        return SignedIn(result, StatusCodes.Status201Created);
    }

    [HttpPost("login", Name = "login")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Login(
        [FromBody] LoginRequest request,
        [FromServices] ICommandHandler<LoginCommand, AuthResult> handler,
        CancellationToken ct)
    {
        var result = await handler.HandleAsync(new LoginCommand(request.Email, request.Password), ct);
        return SignedIn(result, StatusCodes.Status200OK);
    }

    /// <summary>Exchanges the refresh cookie for a new access token and a new refresh cookie.</summary>
    [HttpPost("refresh", Name = "refreshSession")]
    [ProducesResponseType<AuthResponse>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refresh(
        [FromServices] ICommandHandler<RefreshCommand, AuthResult> handler,
        CancellationToken ct)
    {
        var result = await handler.HandleAsync(new RefreshCommand(_refreshCookie.Read(Request)), ct);
        if (result.IsFailure)
        {
            // Whatever went wrong, the cookie is useless now.
            _refreshCookie.Clear(Response);
            return result.Error!.ToProblem(HttpContext);
        }

        return SignedIn(result, StatusCodes.Status200OK);
    }

    /// <summary>Revokes the refresh token and clears the cookie. Always succeeds.</summary>
    [HttpPost("logout", Name = "logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(
        [FromServices] ICommandHandler<LogoutCommand, Unit> handler,
        CancellationToken ct)
    {
        await handler.HandleAsync(new LogoutCommand(_refreshCookie.Read(Request)), ct);
        _refreshCookie.Clear(Response);
        return NoContent();
    }

    private ObjectResult SignedIn(Result<AuthResult> result, int successStatus)
    {
        if (result.IsFailure)
        {
            return result.Error!.ToProblem(HttpContext);
        }

        var auth = result.Value;
        _refreshCookie.Append(Response, auth.RefreshToken, auth.RefreshExpiresAt);

        return StatusCode(successStatus, new AuthResponse(
            auth.AccessToken,
            AuthResponse.BearerTokenType,
            auth.ExpiresAt,
            new AuthUserResponse(auth.User.Id, auth.User.DisplayName)));
    }
}
