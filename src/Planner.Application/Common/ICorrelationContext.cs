namespace Planner.Application.Common;

/// <summary>Correlation id of the current request, recorded in the audit log. Implemented by the host.</summary>
public interface ICorrelationContext
{
    string? CorrelationId { get; }
}
