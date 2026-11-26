using Planner.Application.Common;

namespace Planner.WebApi.Middleware;

/// <summary>The correlation id that <see cref="CorrelationIdMiddleware"/> stored for the current request.</summary>
public sealed class HttpCorrelationContext : ICorrelationContext
{
    private readonly IHttpContextAccessor _accessor;

    public HttpCorrelationContext(IHttpContextAccessor accessor)
    {
        _accessor = accessor;
    }

    public string? CorrelationId
        => _accessor.HttpContext?.Items[CorrelationIdMiddleware.ItemKey] as string;
}
