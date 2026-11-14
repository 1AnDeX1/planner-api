using Microsoft.Extensions.Logging;

namespace Planner.Application.Common.Behaviors;

/// <summary>Outermost decorator: logs handler name, duration and outcome (error code only).</summary>
public sealed class LoggingCommandDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    ILogger<LoggingCommandDecorator<TCommand, TResult>> logger,
    TimeProvider timeProvider) : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    public async Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken ct)
    {
        var started = timeProvider.GetTimestamp();
        try
        {
            var result = await inner.HandleAsync(command, ct);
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
