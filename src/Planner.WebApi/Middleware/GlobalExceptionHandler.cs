using Microsoft.AspNetCore.Diagnostics;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Middleware;

/// <summary>Turns any unhandled exception into a 500 problem response with <c>code = "unexpected"</c> (no details, no stack trace).</summary>
public sealed partial class GlobalExceptionHandler : IExceptionHandler
{
    public const string UnexpectedCode = "unexpected";

    // Non-standard status commonly used for "client closed the request"; nobody reads the body.
    private const int ClientClosedRequest = 499;

    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger)
    {
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            httpContext.Response.StatusCode = ClientClosedRequest;
            return true;
        }

        // A body without a declared length that grew past the limit: the server stops reading and throws; the answer is the same as for a declared one.
        if (exception is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge })
        {
            await RequestBodyLimitMiddleware.WriteTooLargeAsync(httpContext);
            return true;
        }

        LogUnhandled(_logger, exception);

        var problem = ProblemDetailsMapper.Create(httpContext, StatusCodes.Status500InternalServerError, UnexpectedCode);
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(problem, options: null, ProblemDetailsMapper.ContentType, cancellationToken);
        return true;
    }

    [LoggerMessage(EventId = 100, Level = LogLevel.Error, Message = "Unhandled exception")]
    private static partial void LogUnhandled(ILogger logger, Exception exception);
}
