using Serilog.Context;

namespace Planner.WebApi.Middleware;

/// <summary>
/// Reads or generates <c>X-Correlation-Id</c>, echoes it in the response and adds it to every log event of the request.
/// </summary>
public sealed class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";
    public const string LogPropertyName = "CorrelationId";

    /// <summary>Key in <c>HttpContext.Items</c>, read by <see cref="HttpCorrelationContext"/>.</summary>
    public const string ItemKey = "Planner.CorrelationId";

    private const int MaxLength = 64;

    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[HeaderName].FirstOrDefault();
        if (!IsValid(correlationId))
        {
            correlationId = Guid.NewGuid().ToString("N");
        }

        context.Items[ItemKey] = correlationId;

        // OnStarting: the exception handler clears the response headers, so set the header when the response begins.
        context.Response.OnStarting(
            static state =>
            {
                var (httpContext, id) = ((HttpContext, string))state;
                httpContext.Response.Headers[HeaderName] = id;
                return Task.CompletedTask;
            },
            (context, correlationId!));

        using (LogContext.PushProperty(LogPropertyName, correlationId))
        {
            await _next(context);
        }
    }

    // Client-supplied value ends up in logs and a header: accept only a short, harmless token.
    private static bool IsValid(string? value)
        => !string.IsNullOrEmpty(value)
           && value.Length <= MaxLength
           && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
