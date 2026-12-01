using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Extensions.RateLimiting;

/// <summary>
/// The rate limiter of the API (built into ASP.NET Core): a global limit for everything but the probes and the OpenAPI file, and
/// five named policies that controllers opt into. The limits are read from <see cref="RateLimitingOptions"/> when a client is first seen,
/// not while services are registered, so that configuration given after registration (tests) is honoured.
/// A client is <c>user:&lt;id&gt;</c> when signed in, otherwise <c>ip:&lt;address&gt;</c>; the <c>auth</c> policy always uses the address,
/// because nobody is signed in when they sign in.
/// </summary>
public static class RateLimitingExtensions
{
    public const string RateLimitedCode = "rate.limited";

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    public static IServiceCollection AddPlannerRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<RateLimitingOptions>().BindConfiguration(RateLimitingOptions.SectionName);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRejectionAsync;

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var settings = Settings(context);
                if (!settings.Enabled || IsExempt(context.Request.Path))
                {
                    return RateLimitPartition.GetNoLimiter("unlimited");
                }

                return Window(ClientKey(context), settings.DefaultPerMinute, Minute);
            });

            options.AddPolicy(RateLimitPolicies.Auth, context => Policy(context, o => o.AuthPerMinute, Minute, byUser: false));
            options.AddPolicy(RateLimitPolicies.Forecast, context => Policy(context, o => o.ForecastPerMinute, Minute, byUser: true));
            options.AddPolicy(RateLimitPolicies.Sync, context => Policy(context, o => o.SyncPerMinute, Minute, byUser: true));
            options.AddPolicy(RateLimitPolicies.Admin, context => Policy(context, o => o.AdminPerHour, Hour, byUser: true));
            options.AddPolicy(RateLimitPolicies.SprintPreview, context => Policy(context, o => o.SprintPreviewPerMinute, Minute, byUser: true));
        });

        return services;
    }

    private static RateLimitPartition<string> Policy(HttpContext context, Func<RateLimitingOptions, int> limit, TimeSpan window, bool byUser)
    {
        var settings = Settings(context);
        if (!settings.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("unlimited");
        }

        return Window(byUser ? ClientKey(context) : AddressKey(context), limit(settings), window);
    }

    private static RateLimitPartition<string> Window(string key, int permitLimit, TimeSpan window)
        => RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, permitLimit),
            Window = window,
            QueueLimit = 0,
            AutoReplenishment = true,
        });

    private static RateLimitingOptions Settings(HttpContext context)
        => context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;

    // The probes of the orchestrator and the OpenAPI file must never be refused.
    private static bool IsExempt(PathString path)
        => path.StartsWithSegments("/health") || path.StartsWithSegments("/openapi");

    private static string ClientKey(HttpContext context)
        => context.User.Identity?.IsAuthenticated == true && context.User.FindFirst("sub")?.Value is { Length: > 0 } user
            ? $"user:{user}"
            : AddressKey(context);

    // Behind a proxy the address is the one the forwarded-headers middleware restored (only from known proxies).
    private static string AddressKey(HttpContext context) => $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : Minute;
        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));

        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        await http.Response.WriteAsJsonAsync(
            ProblemDetailsMapper.Create(http, StatusCodes.Status429TooManyRequests, RateLimitedCode),
            options: null,
            ProblemDetailsMapper.ContentType,
            cancellationToken);
    }
}
