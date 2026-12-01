using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Domain.Sprints;

namespace Planner.Application.UnitTests.Fakes;

internal sealed class InMemorySprintPlanRepository : ISprintPlanRepository
{
    public List<SprintPlan> Items { get; } = [];

    public List<IReadOnlyList<SprintPlanItem>> Replacements { get; } = [];

    public Task<SprintPlan?> GetOwnedAsync(Guid projectId, Guid planId, Guid userId, bool track, CancellationToken ct)
        => Task.FromResult(Items.FirstOrDefault(p => p.Id == planId && p.ProjectId == projectId && p.OwnerUserId == userId));

    public Task<bool> NameExistsAsync(Guid projectId, Guid userId, string name, Guid? exceptPlanId, CancellationToken ct)
        => Task.FromResult(Items.Any(p => p.ProjectId == projectId && p.OwnerUserId == userId && p.Name == name && p.Id != exceptPlanId));

    public void Add(SprintPlan plan) => Items.Add(plan);

    public void Remove(SprintPlan plan) => Items.Remove(plan);

    public Task ReplaceItemsAsync(Guid planId, IReadOnlyCollection<SprintPlanItem> items, CancellationToken ct)
    {
        Replacements.Add([.. items]);
        return Task.CompletedTask;
    }
}

/// <summary>The candidates read from the forecasts in memory, filtered by their owner as the real query is.</summary>
internal sealed class FakeSprintPlanQueries : ISprintPlanQueries
{
    private readonly InMemoryPredictionRepository _predictions;
    private readonly InMemorySprintPlanRepository _plans;

    public FakeSprintPlanQueries(InMemoryPredictionRepository predictions, InMemorySprintPlanRepository plans)
    {
        _predictions = predictions;
        _plans = plans;
    }

    /// <summary>Forecasts that behave as ones saved before plan 16: without a sample.</summary>
    public HashSet<Guid> WithoutSample { get; } = [];

    public Task<IReadOnlyList<SprintCandidate>> ListCandidatesAsync(Guid projectId, Guid userId, IReadOnlyCollection<Guid> forecastIds, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<SprintCandidate>>(
            [
                .. _predictions.Items
                    .Where(p => p.ProjectId == projectId && p.CreatedByUserId == userId && forecastIds.Contains(p.Id))
                    .Select(p => new SprintCandidate(
                        p.Id,
                        p.ProjectId,
                        p.CreatedByUserId,
                        p.Status,
                        p.AbstainReason,
                        WithoutSample.Contains(p.Id) ? null : p.SampleMinutes,
                        p.UserEstimateMinutes,
                        p.Confidence)),
            ]);

    public Task<PagedResult<SprintPlanSummary>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
    {
        var own = _plans.Items
            .Where(p => p.ProjectId == projectId && p.OwnerUserId == userId)
            .OrderByDescending(p => p.UpdatedAt)
            .ThenByDescending(p => p.Id)
            .ToArray();
        var items = own.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new SprintPlanSummary(p.Id, p.Name, p.CapacityMinutes, p.Confidence, p.ForecastIds, p.InputHash, p.Result, p.ComputedAt, p.UpdatedAt))
            .ToArray();

        return Task.FromResult(new PagedResult<SprintPlanSummary>(items, page, pageSize, own.Length));
    }
}
