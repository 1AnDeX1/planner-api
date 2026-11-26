using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Infrastructure.Identity;
using Planner.WebApi.Auth;
using Planner.WebApi.Mapping;
using Planner.WebApi.Middleware;

namespace Planner.WebApi.Extensions;

/// <summary>
/// Composition root for authentication: JWT bearer validation, "everything requires sign-in" as the fallback policy,
/// and the host-side implementations of the security ports. Uses Infrastructure's <see cref="JwtOptions"/> so that the key
/// that signs tokens and the key that validates them cannot differ.
/// </summary>
public static class AuthenticationExtensions
{
    public const string UnauthorizedCode = "auth.unauthorized";
    public const string ForbiddenCode = "auth.forbidden";

    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    public static IServiceCollection AddPlannerAuthentication(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddScoped<ICorrelationContext, HttpCorrelationContext>();
        services.AddSingleton<RefreshCookie>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.ConfigureOptions<ConfigureJwtBearer>();

        // A weak or missing signing key must stop the application at start, not at the first request.
        var jwtOptions = services.AddOptions<JwtOptions>();
        if (!BuildTimeHost.IsGeneratingOpenApiDocument)
        {
            jwtOptions.ValidateOnStart();
        }

        services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        return services;
    }

    /// <summary>Reads <see cref="JwtOptions"/> lazily, so a missing configuration fails the start (validation) and not the build tools.</summary>
    private sealed class ConfigureJwtBearer : IConfigureNamedOptions<JwtBearerOptions>
    {
        private readonly IOptions<JwtOptions> _jwtOptions;

        public ConfigureJwtBearer(IOptions<JwtOptions> jwtOptions)
        {
            _jwtOptions = jwtOptions;
        }

        public void Configure(string? name, JwtBearerOptions options)
        {
            if (name != JwtBearerDefaults.AuthenticationScheme)
            {
                return;
            }

            var jwt = _jwtOptions.Value;

            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = jwt.Issuer,
                ValidateAudience = true,
                ValidAudience = jwt.Audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = ClockSkew,
                NameClaimType = "name",
            };

            options.Events = new JwtBearerEvents
            {
                OnChallenge = WriteUnauthorizedAsync,
                OnForbidden = WriteForbiddenAsync,
            };
        }

        public void Configure(JwtBearerOptions options) => Configure(JwtBearerDefaults.AuthenticationScheme, options);

        // Same shape as every other error: problem details with a stable code, never the default empty 401/403.
        private static Task WriteUnauthorizedAsync(JwtBearerChallengeContext context)
        {
            context.HandleResponse();
            context.Response.Headers.WWWAuthenticate = JwtBearerDefaults.AuthenticationScheme;
            return WriteProblemAsync(context.HttpContext, StatusCodes.Status401Unauthorized, UnauthorizedCode);
        }

        private static Task WriteForbiddenAsync(ForbiddenContext context)
            => WriteProblemAsync(context.HttpContext, StatusCodes.Status403Forbidden, ForbiddenCode);

        private static Task WriteProblemAsync(HttpContext httpContext, int status, string code)
        {
            httpContext.Response.StatusCode = status;
            return httpContext.Response.WriteAsJsonAsync(
                ProblemDetailsMapper.Create(httpContext, status, code),
                options: null,
                ProblemDetailsMapper.ContentType,
                httpContext.RequestAborted);
        }
    }
}
