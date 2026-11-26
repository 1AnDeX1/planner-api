namespace Planner.Application.Abstractions.Persistence;

/// <summary>Eligible issues of a project by the source of their target time.</summary>
public sealed record EligibleBySource(int Worklog, int Estimate)
{
    public int Total => Worklog + Estimate;
}

/// <summary>How many completed issues of the project can serve as analogs (the basis of its readiness level).</summary>
public interface IProjectReadinessProvider
{
    Task<EligibleBySource> GetEligibleAsync(Guid projectId, CancellationToken ct);
}
