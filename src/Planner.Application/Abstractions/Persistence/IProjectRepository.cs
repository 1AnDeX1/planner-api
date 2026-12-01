using Planner.Domain.Projects;

namespace Planner.Application.Abstractions.Persistence;

public interface IProjectRepository
{
    /// <summary>The tracked aggregate with its members and statuses, or null.</summary>
    Task<Project?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Reads the project's own values again from the database, dropping unsaved changes of them. A long process (an import) does this
    /// before it changes the project, so that a setting a team lead changed meanwhile is neither lost nor a concurrency conflict.
    /// </summary>
    Task ReloadAsync(Project project, CancellationToken ct);

    /// <summary>Whether the connection already has a project with this tracker key.</summary>
    Task<bool> ExistsAsync(Guid connectionId, string externalKey, CancellationToken ct);

    void Add(Project project);

    void Remove(Project project);

    /// <summary>
    /// Deletes the project with everything that belongs to it, table by table, in the transaction of the caller: status intervals, issues
    /// (with their features and raw history), predictions (with their analogs), sync runs, members, statuses, the project itself.
    /// Trackers' people and connections stay. Returns the number of issues deleted. Not undoable.
    /// </summary>
    Task<int> DeleteWithDataAsync(Guid projectId, CancellationToken ct);
}
