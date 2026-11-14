using Microsoft.Extensions.Logging;

namespace Planner.Application.Common.Behaviors;

/// <summary>Log messages of the logging decorators. Never includes the content of commands or queries.</summary>
internal static partial class HandlerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{Handler} succeeded in {ElapsedMs} ms")]
    public static partial void Succeeded(ILogger logger, string handler, double elapsedMs);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "{Handler} failed in {ElapsedMs} ms: {ErrorCode} ({ErrorType})")]
    public static partial void Failed(ILogger logger, string handler, double elapsedMs, string errorCode, ErrorType errorType);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "{Handler} failed in {ElapsedMs} ms: {ErrorCode} ({ErrorType})")]
    public static partial void FailedUnexpectedly(ILogger logger, string handler, double elapsedMs, string errorCode, ErrorType errorType);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "{Handler} threw {ExceptionType} after {ElapsedMs} ms")]
    public static partial void Threw(ILogger logger, string handler, string exceptionType, double elapsedMs);

    public static void Log(ILogger logger, string handler, Result result, double elapsedMs)
    {
        if (result.IsSuccess)
        {
            Succeeded(logger, handler, elapsedMs);
        }
        else if (result.Error!.Type == ErrorType.Unexpected)
        {
            FailedUnexpectedly(logger, handler, elapsedMs, result.Error.Code, result.Error.Type);
        }
        else
        {
            Failed(logger, handler, elapsedMs, result.Error.Code, result.Error.Type);
        }
    }
}
