namespace Planner.WebApi.Extensions.Hardening;

/// <summary>
/// Security headers on every response, errors included (they are added when the response starts, which also survives the exception
/// handler clearing the response), and <c>Cache-Control: no-store</c> for the responses that carry personal data.
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;

    public SecurityHeadersMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cross-Origin-Resource-Policy"] = "same-site";
            headers.Remove("Server");

            if (IsPersonal(path))
            {
                headers.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });

        return _next(context);
    }

    /// <summary>
    /// The sign-in endpoints, everything of the signed-in user, forecasts, sprint plans, the open issues of the backlog, links between users
    /// and tracker accounts, the trust page, the analytics and the overview of a project. Matched on whole path segments, so a project called
    /// "forecasts-x" would not match.
    /// </summary>
    public static bool IsPersonal(PathString path)
    {
        if (path.StartsWithSegments("/api/v1/auth") || path.StartsWithSegments("/api/v1/me"))
        {
            return true;
        }

        foreach (var segment in (path.Value ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "forecasts" or "sprint-plans" or "backlog" or "tracker-links" or "trust" or "analytics" or "overview")
            {
                return true;
            }
        }

        return false;
    }
}
