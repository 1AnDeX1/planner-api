using Planner.Application.Common;

namespace Planner.WebApi.Middleware;

/// <summary>The correlation id that <see cref="CorrelationIdMiddleware"/> stored for the current request.</summary>
public sealed class HttpCorrelationContext(IHttpContextAccessor accessor) : ICorrelationContext
{
    public string? CorrelationId
        => accessor.HttpContext?.Items[CorrelationIdMiddleware.ItemKey] as string;
}
