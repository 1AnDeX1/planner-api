using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Infrastructure.Persistence.Repositories;

public sealed class ProjectRepository : IProjectRepository
{
    private readonly AppDbContext _db;

    public ProjectRepository(AppDbContext db)
    {
        _db = db;
    }

    public Task<Project?> GetAsync(Guid id, CancellationToken ct)
        => _db.Projects
            .Include(project => project.Members)
            .AsSplitQuery()
            .FirstOrDefaultAsync(project => project.Id == id, ct);

    public Task ReloadAsync(Project project, CancellationToken ct) => _db.Entry(project).ReloadAsync(ct);

    public Task<bool> ExistsAsync(Guid connectionId, string externalKey, CancellationToken ct)
        => _db.Projects.AsNoTracking().AnyAsync(project => project.ConnectionId == connectionId && project.ExternalKey == externalKey, ct);

    public void Add(Project project) => _db.Projects.Add(project);

    public void Remove(Project project) => _db.Projects.Remove(project);

    public async Task<int> DeleteWithDataAsync(Guid projectId, CancellationToken ct)
    {
        // Called from a command, the work is already in the transaction of the unit of work; on its own it opens one, so that a failure
        // half way cannot leave a project without its issues.
        if (_db.Database.CurrentTransaction is not null)
        {
            return await DeleteAllAsync(projectId, ct);
        }

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);
        var deleted = await DeleteAllAsync(projectId, ct);
        await transaction.CommitAsync(ct);
        return deleted;
    }

    /// <summary>
    /// Every table that refers to the project, children first (docs/DATABASE.md 4.3-4.15). The order does not rely on the cascades being
    /// quick or complete: the issues, sprint plans, predictions, runs and members are each deleted by their own statement, and
    /// what hangs on them (issue features of both variants, plan items, prediction analogs) goes with them by the database's cascade.
    /// The foreign key from <c>prediction_analog</c> is deferred, so a row that still points at an issue
    /// deleted a moment ago is harmless until the commit, when its own parent is gone too.
    /// </summary>
    private async Task<int> DeleteAllAsync(Guid projectId, CancellationToken ct)
    {
        var issues = await _db.Issues.Where(issue => issue.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await _db.SprintPlans.Where(plan => plan.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await _db.Predictions.Where(prediction => prediction.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await _db.SyncRuns.Where(run => run.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await _db.Set<ProjectMember>().Where(member => member.ProjectId == projectId).ExecuteDeleteAsync(ct);
        await _db.Projects.Where(project => project.Id == projectId).ExecuteDeleteAsync(ct);

        return issues;
    }
}
