using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Extensions.Hardening;

/// <summary>
/// Refuses a request whose declared body is larger than the limit of its endpoint (<c>413</c>, code <c>request.too_large</c>) and tells
/// the server the limit for bodies that declare no length (chunked): reading past it then throws, and the exception handler answers 413 too.
/// </summary>
public sealed class RequestBodyLimitMiddleware
{
    public const string TooLargeCode = "request.too_large";

    private readonly RequestDelegate _next;
    private readonly IOptions<HttpOptions> _options;

    public RequestBodyLimitMiddleware(RequestDelegate next, IOptions<HttpOptions> options)
    {
        _next = next;
        _options = options;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var kilobytes = context.GetEndpoint()?.Metadata.GetMetadata<RequestBodyLimitAttribute>()?.Kilobytes ?? _options.Value.MaxRequestBodyKb;
        var limit = Math.Max(1, kilobytes) * 1024L;

        if (context.Request.ContentLength > limit)
        {
            await WriteTooLargeAsync(context);
            return;
        }

        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = limit;
        }

        await _next(context);
    }

    public static Task WriteTooLargeAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return context.Response.WriteAsJsonAsync(
            ProblemDetailsMapper.Create(context, StatusCodes.Status413PayloadTooLarge, TooLargeCode),
            options: null,
            ProblemDetailsMapper.ContentType,
            context.RequestAborted);
    }
}
