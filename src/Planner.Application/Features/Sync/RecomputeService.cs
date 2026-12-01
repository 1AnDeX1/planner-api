using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Domain.Projects;

namespace Planner.Application.Features.Sync;

/// <summary>
/// Brings the stored issues of a project up to date with its complexity mapping. Never asks the tracker: the snapshot holds the story
/// points, the complexity is only their image under the mapping. (There are no status roles or calendar to recompute: plan 13.) It also builds
/// the final features (plan 20) that are missing, from the stored fields of the issues.
/// </summary>
public sealed class RecomputeService
{
    public const int PageSize = 200;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IImportQueries _queries;
    private readonly IIssueRepository _issues;
    private readonly FinalFeaturesBackfill _finalFeatures;

    public RecomputeService(IUnitOfWork unitOfWork, IImportQueries queries, IIssueRepository issues, FinalFeaturesBackfill finalFeatures)
    {
        _unitOfWork = unitOfWork;
        _queries = queries;
        _issues = issues;
        _finalFeatures = finalFeatures;
    }

    /// <summary>
    /// Recomputes every stale issue, 200 at a time (one transaction each), and returns how many it recomputed.
    /// <paramref name="progress"/> is told the running total after every page. Does not touch <c>index_version</c>: the caller does.
    /// </summary>
    public async Task<Result<int>> RecomputeStaleAsync(Project project, Func<int, CancellationToken, Task>? progress, TimeProvider timeProvider, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var total = 0;
        while (true)
        {
            var ids = await _queries.ListStaleIssueIdsAsync(project.Id, project.ComplexityMappingVersion, PageSize, ct);
            if (ids.Count == 0)
            {
                // The final features follow the stored fields; those the import has not built yet are built here (plan 20).
                var final = await _finalFeatures.FillAsync(project.Id, ct);
                return final.IsFailure ? final.Error! : total;
            }

            var page = await _unitOfWork.ExecuteAsync(
                async token =>
                {
                    foreach (var id in ids)
                    {
                        if (await _issues.GetAsync(id, token) is { } issue)
                        {
                            issue.ApplyComplexity(project.ComplexityMapping, project.ComplexityMappingVersion);
                        }
                    }

                    return Result.Success(ids.Count);
                },
                ct);
            if (page.IsFailure)
            {
                return page.Error!;
            }

            total += page.Value;
            if (progress is not null)
            {
                await progress(total, ct);
            }
        }
    }
}
