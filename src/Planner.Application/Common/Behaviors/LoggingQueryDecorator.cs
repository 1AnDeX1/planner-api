using Microsoft.Extensions.Logging;

namespace Planner.Application.Common.Behaviors;

/// <summary>Outermost decorator: logs handler name, duration and outcome (error code only).</summary>
public sealed class LoggingQueryDecorator<TQuery, TResult>(
    IQueryHandler<TQuery, TResult> inner,
    ILogger<LoggingQueryDecorator<TQuery, TResult>> logger,
    TimeProvider timeProvider) : IQueryHandler<TQuery, TResult>
    where TQuery : IQuery<TResult>
{
    private static readonly string HandlerName = typeof(TQuery).Name;

    public async Task<Result<TResult>> HandleAsync(TQuery query, CancellationToken ct)
    {
        var started = timeProvider.GetTimestamp();
        try
        {
            var result = await inner.HandleAsync(query, ct);
            HandlerLog.Log(logger, HandlerName, result, timeProvider.GetElapsedTime(started).TotalMilliseconds);
            return result;
        }
        catch (Exception ex) when (LogThrown(ex, started))
        {
            throw; // never reached: the filter returns false, so the exception propagates to the exception handler
        }
    }

    private bool LogThrown(Exception ex, long started)
    {
        HandlerLog.Threw(logger, HandlerName, ex.GetType().Name, timeProvider.GetElapsedTime(started).TotalMilliseconds);
        return false;
    }
}
