namespace Planner.Application.Abstractions.Persistence;

/// <summary>How many completed issues of the project can serve as analogs (the basis of its readiness level).</summary>
public interface IProjectReadinessProvider
{
    Task<int> GetEligibleCountAsync(Guid projectId, CancellationToken ct);
}
