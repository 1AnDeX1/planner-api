using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Domain.Issues;

namespace Planner.Application.Features.Forecasts;

/// <summary>
/// Builds the final features (plan 20, ADR 0017) of the usable issues of a project that do not have them of the current version, from the
/// fields the issue already stores; the tracker is never asked. Run before the history of the final variant is read (so a model of that
/// variant is never built from a part of the history), by a recomputation, and before the extraction of concepts. The result is the same as the
/// final features an import builds: both come from <see cref="Issue.RebuildFinalFeatures"/> over the same fields.
/// </summary>
public sealed class FinalFeaturesBackfill
{
    public const int PageSize = 200;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IImportQueries _queries;
    private readonly IIssueRepository _issues;
    private readonly TimeProvider _timeProvider;

    public FinalFeaturesBackfill(IUnitOfWork unitOfWork, IImportQueries queries, IIssueRepository issues, TimeProvider timeProvider)
    {
        _unitOfWork = unitOfWork;
        _queries = queries;
        _issues = issues;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Fills what is missing, 200 issues per transaction, and returns how many were built. Does not touch <c>index_version</c>. Must not be called
    /// inside a transaction: every page has to be committed before the next one is listed. An import that runs at the same time waits for the page
    /// (and the page for the import): both take the lock of the features first.
    /// </summary>
    public async Task<Result<int>> FillAsync(Guid projectId, CancellationToken ct)
    {
        var total = 0;
        while (true)
        {
            // The usual case (nothing is missing) costs one read and no transaction.
            if ((await _queries.ListIssuesWithoutFinalFeaturesAsync(projectId, IssueFeatures.CurrentVersion, 1, ct)).Count == 0)
            {
                return total;
            }

            IReadOnlyList<Issue> loaded = [];
            var page = await _unitOfWork.ExecuteAsync(
                async token =>
                {
                    await _issues.LockFeaturesAsync(projectId, token);

                    // Listed again under the lock: what an import or another backfill built meanwhile is not built twice.
                    var ids = await _queries.ListIssuesWithoutFinalFeaturesAsync(projectId, IssueFeatures.CurrentVersion, PageSize, token);
                    var now = _timeProvider.GetUtcNow();
                    loaded = await _issues.ListAsync(ids, token);
                    foreach (var issue in loaded)
                    {
                        issue.RebuildFinalFeatures(now);
                    }

                    return Result.Success(ids.Count);
                },
                ct);
            if (page.IsFailure)
            {
                return page.Error!;
            }

            // Saved and committed: the context need not keep them.
            _issues.Release(loaded);
            total += page.Value;
        }
    }
}
