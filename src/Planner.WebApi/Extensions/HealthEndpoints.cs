using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Planner.Infrastructure.Persistence;

namespace Planner.WebApi.Extensions;

/// <summary>
/// <c>/health/live</c> (the process answers; no dependency is touched) and <c>/health/ready</c> (the database is reachable and migrated, the
/// Hangfire storage answers). Public, because probes carry no token, and the body is only <c>{"status":"ok"}</c> or <c>{"status":"degraded"}</c>:
/// no detail about the system ever leaves through them.
/// </summary>
public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapPlannerHealth(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false, ResponseWriter = WriteStatusAsync }).AllowAnonymous();
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(DatabaseHealthCheck.ReadyTag), ResponseWriter = WriteStatusAsync }).AllowAnonymous();
        return endpoints;
    }

    private static Task WriteStatusAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(report.Status == HealthStatus.Healthy ? "{\"status\":\"ok\"}" : "{\"status\":\"degraded\"}", context.RequestAborted);
    }
}
