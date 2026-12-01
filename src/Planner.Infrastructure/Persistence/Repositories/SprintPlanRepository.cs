using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Sprints;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class SprintPlanRepository : ISprintPlanRepository
{
    private readonly AppDbContext _db;

    public SprintPlanRepository(AppDbContext db)
    {
        _db = db;
    }

    public async Task<SprintPlan?> GetOwnedAsync(Guid projectId, Guid planId, Guid userId, bool track, CancellationToken ct)
    {
        IQueryable<SprintPlan> query = _db.SprintPlans.Include(p => p.Items);
        if (!track)
        {
            query = query.AsNoTracking();
        }

        // The owner is part of the query, not only of the use case (rule 7 of the project): a plan of somebody else is never loaded.
        return await query.SingleOrDefaultAsync(p => p.Id == planId && p.ProjectId == projectId && p.OwnerUserId == userId, ct);
    }

    public Task<bool> NameExistsAsync(Guid projectId, Guid userId, string name, Guid? exceptPlanId, CancellationToken ct)
        => _db.SprintPlans.AsNoTracking().AnyAsync(
            p => p.ProjectId == projectId && p.OwnerUserId == userId && p.Name == name && p.Id != exceptPlanId,
            ct);

    public void Add(SprintPlan plan) => _db.SprintPlans.Add(plan);

    public void Remove(SprintPlan plan) => _db.SprintPlans.Remove(plan);

    public async Task ReplaceItemsAsync(Guid planId, IReadOnlyCollection<SprintPlanItem> items, CancellationToken ct)
    {
        var replacement = items.ToHashSet();

        // The same way as the analogs of a forecast (PredictionRepository): the old rows are forgotten without change detection (which would
        // see two rows with one key), deleted by a statement of their own, and the new ones are inserted with the rest of the changes.
        var detection = _db.ChangeTracker.AutoDetectChangesEnabled;
        _db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            foreach (var entry in _db.ChangeTracker.Entries<SprintPlanItem>().Where(e => e.Entity.PlanId == planId).ToList())
            {
                if (!replacement.Contains(entry.Entity))
                {
                    entry.State = EntityState.Detached;
                }
            }

            await _db.Set<SprintPlanItem>().Where(i => i.PlanId == planId).ExecuteDeleteAsync(ct);

            foreach (var item in items)
            {
                if (_db.Entry(item).State == EntityState.Detached)
                {
                    _db.Add(item);
                }
            }
        }
        finally
        {
            _db.ChangeTracker.AutoDetectChangesEnabled = detection;
        }
    }
}
