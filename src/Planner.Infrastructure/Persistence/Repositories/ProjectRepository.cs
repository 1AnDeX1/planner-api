using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class ProjectRepository(AppDbContext db) : IProjectRepository
{
    public Task<Project?> GetAsync(Guid id, CancellationToken ct)
        => db.Projects
            .Include(project => project.Members)
            .Include(project => project.Statuses)
            .AsSplitQuery()
            .FirstOrDefaultAsync(project => project.Id == id, ct);

    public Task<bool> ExistsAsync(Guid connectionId, string externalKey, CancellationToken ct)
        => db.Projects.AsNoTracking().AnyAsync(project => project.ConnectionId == connectionId && project.ExternalKey == externalKey, ct);

    public void Add(Project project) => db.Projects.Add(project);

    public void Remove(Project project) => db.Projects.Remove(project);

    public async Task<int> DeleteWithDataAsync(Guid projectId, CancellationToken ct)
    {
        // Called from a command, the work is already in the transaction of the unit of work; on its own it opens one, so that a failure
        // half way cannot leave a project without its issues.
        if (db.Database.CurrentTransaction is not null)
        {
            return await DeleteAllAsync(projectId, ct);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var deleted = await DeleteAllAsync(projectId, ct);
        await transaction.CommitAsync(ct);
        return deleted;
    }

    /// <summary>
    /// Every table that refers to the project, children first (docs/DATABASE.md 4.3-4.15). The order does not rely on the cascades being
    /// quick or complete: the intervals, issues, predictions, runs, members and statuses are each deleted by their own statement, and
    /// what hangs on them (issue features and raw history, prediction analogs) goes with them by the database's cascade.
    /// The foreign keys from <c>status_interval</c> and <c>prediction_analog</c> are deferred, so a row that still points at an issue or a
    /// status deleted a moment ago is harmless until the commit, when its own parent is gone too.
    /// </summary>
    private async Task<int> DeleteAllAsync(Guid projectId, CancellationToken ct)
    {
        var issueIds = db.Issues.Where(issue => issue.ProjectId == projectId).Select(issue => issue.Id);

        await db.Set<StatusInterval>().Where(interval => issueIds.Contains(interval.IssueId)).ExecuteDeleteAsync(ct);
        var issues = await db.Issues.Where(issue => issue.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.Predictions.Where(prediction => prediction.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.SyncRuns.Where(run => run.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.Set<ProjectMember>().Where(member => member.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.Set<ProjectStatus>().Where(status => status.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await db.Projects.Where(project => project.Id == projectId).ExecuteDeleteAsync(ct);

        return issues;
    }
}
