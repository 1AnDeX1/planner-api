using Microsoft.Extensions.Logging;

namespace Planner.Application.Common.Behaviors;

/// <summary>Outermost decorator: logs handler name, duration and outcome (error code only).</summary>
public sealed class LoggingQueryDecorator<TQuery, TResult> : IQueryHandler<TQuery, TResult>
    where TQuery : IQuery<TResult>
{
    private static readonly string HandlerName = typeof(TQuery).Name;

    private readonly IQueryHandler<TQuery, TResult> _inner;
    private readonly ILogger<LoggingQueryDecorator<TQuery, TResult>> _logger;
    private readonly TimeProvider _timeProvider;

    public LoggingQueryDecorator(
        IQueryHandler<TQuery, TResult> inner,
        ILogger<LoggingQueryDecorator<TQuery, TResult>> logger,
        TimeProvider timeProvider)
    {
        _inner = inner;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async Task<Result<TResult>> HandleAsync(TQuery query, CancellationToken ct)
    {
        var started = _timeProvider.GetTimestamp();
        try
        {
            var result = await _inner.HandleAsync(query, ct);
            HandlerLog.Log(_logger, HandlerName, result, _timeProvider.GetElapsedTime(started).TotalMilliseconds);
            return result;
        }
        catch (Exception ex) when (LogThrown(ex, started))
        {
            throw; // never reached: the filter returns false, so the exception propagates to the exception handler
        }
    }

    private bool LogThrown(Exception ex, long started)
    {
        HandlerLog.Threw(_logger, HandlerName, ex.GetType().Name, _timeProvider.GetElapsedTime(started).TotalMilliseconds);
        return false;
    }
}
