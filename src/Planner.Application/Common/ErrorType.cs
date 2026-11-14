namespace Planner.Application.Common;

public enum ErrorType
{
    Validation,
    NotFound,
    Forbidden,
    Conflict,
    Unauthorized,

    /// <summary>A tracker (or another system we call) failed. Mapped to 502, never to 401/403 (see ADR 0006).</summary>
    ExternalService,

    Unexpected,
}
