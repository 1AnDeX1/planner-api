using Planner.Domain.Sprints;

namespace Planner.Application.Abstractions.Persistence;

public interface ISprintPlanRepository
{
    /// <summary>
    /// The plan of this project owned by this user, with its tasks, or null (also when it belongs to somebody else: the filter is part of
    /// the query). <paramref name="track"/> is false for reading only.
    /// </summary>
    Task<SprintPlan?> GetOwnedAsync(Guid projectId, Guid planId, Guid userId, bool track, CancellationToken ct);

    /// <summary>Whether the user already has a plan of exactly this name in the project, apart from <paramref name="exceptPlanId"/>.</summary>
    Task<bool> NameExistsAsync(Guid projectId, Guid userId, string name, Guid? exceptPlanId, CancellationToken ct);

    void Add(SprintPlan plan);

    void Remove(SprintPlan plan);

    /// <summary>
    /// Saves the tasks an update put into the (tracked) plan in place of the old ones: deletes the stored rows and inserts the new ones in the
    /// current transaction. Not left to the change tracker: old and new rows share keys, and positions swap under a unique index.
    /// </summary>
    Task ReplaceItemsAsync(Guid planId, IReadOnlyCollection<SprintPlanItem> items, CancellationToken ct);
}
