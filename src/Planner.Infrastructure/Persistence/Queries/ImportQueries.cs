using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Domain.Issues;

namespace Planner.Infrastructure.Persistence.Queries;

public sealed class ImportQueries : IImportQueries
{
    private readonly AppDbContext _db;

    public ImportQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<string>> ListStoredExternalIdsAsync(Guid projectId, CancellationToken ct)
        => await _db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId)
            .Select(issue => issue.ExternalId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> ListStaleIssueIdsAsync(Guid projectId, int complexityMappingVersion, int take, CancellationToken ct)
        => await Stale(projectId, complexityMappingVersion)
            .OrderBy(issue => issue.Id)
            .Select(issue => issue.Id)
            .Take(take)
            .ToListAsync(ct);

    public Task<int> CountStaleAsync(Guid projectId, int complexityMappingVersion, CancellationToken ct)
        => Stale(projectId, complexityMappingVersion).CountAsync(ct);

    public Task<ProjectVersions> GetVersionsAsync(Guid projectId, CancellationToken ct)
        => _db.Projects.AsNoTracking()
            .Where(project => project.Id == projectId)
            .Select(project => new ProjectVersions(project.ComplexityMappingVersion))
            .SingleAsync(ct);

    public async Task<IReadOnlyList<decimal>> ListStoryPointsForComplexityAsync(Guid projectId, CancellationToken ct)
        => await _db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId
                            && !issue.DeletedInTracker
                            && issue.CompletedAt != null
                            && issue.Features != null
                            && issue.Features.StoryPoints != null)
            .Select(issue => issue.Features!.StoryPoints!.Value)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> ListIssuesWithoutFinalFeaturesAsync(Guid projectId, int featureVersion, int take, CancellationToken ct)
        => await _db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && issue.IsEligible && !issue.DeletedInTracker)
            .Where(issue => issue.FinalFeatures == null || issue.FinalFeatures.FeatureVersion != featureVersion)
            .OrderBy(issue => issue.Id)
            .Select(issue => issue.Id)
            .Take(take)
            .ToListAsync(ct);

    public async Task<EligibilityCounts> CountEligibilityAsync(Guid projectId, CancellationToken ct)
    {
        var groups = await _db.Issues.AsNoTracking()
            .Where(issue => issue.ProjectId == projectId && !issue.DeletedInTracker)
            .GroupBy(issue => issue.IsEligible)
            .Select(group => new { Eligible = group.Key, Count = group.Count() })
            .ToListAsync(ct);

        return new EligibilityCounts(
            groups.Where(group => group.Eligible).Sum(group => group.Count),
            groups.Where(group => !group.Eligible).Sum(group => group.Count));
    }

    /// <summary>Stale: the complexity was computed under another version of the complexity mapping. An issue without a snapshot has no complexity to go stale.</summary>
    internal static IQueryable<Issue> StaleIssues(AppDbContext db, Guid projectId, int complexityMappingVersion)
        => db.Issues.AsNoTracking().Where(issue =>
            issue.ProjectId == projectId
            && issue.Features != null
            && issue.Features.ComplexityMappingVersion != complexityMappingVersion);

    private IQueryable<Issue> Stale(Guid projectId, int complexityMappingVersion)
        => StaleIssues(_db, projectId, complexityMappingVersion);
}
