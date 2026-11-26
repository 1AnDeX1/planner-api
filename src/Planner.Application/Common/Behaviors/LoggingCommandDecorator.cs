using Microsoft.Extensions.Logging;

namespace Planner.Application.Common.Behaviors;

/// <summary>Outermost decorator: logs handler name, duration and outcome (error code only).</summary>
public sealed class LoggingCommandDecorator<TCommand, TResult> : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    private readonly ICommandHandler<TCommand, TResult> _inner;
    private readonly ILogger<LoggingCommandDecorator<TCommand, TResult>> _logger;
    private readonly TimeProvider _timeProvider;

    public LoggingCommandDecorator(
        ICommandHandler<TCommand, TResult> inner,
        ILogger<LoggingCommandDecorator<TCommand, TResult>> logger,
        TimeProvider timeProvider)
    {
        _inner = inner;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken ct)
    {
        var started = _timeProvider.GetTimestamp();
        try
        {
            var result = await _inner.HandleAsync(command, ct);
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
