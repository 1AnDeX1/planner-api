using Planner.Application.Common;
using Planner.Application.Features.Sync;

namespace Planner.Application.Abstractions.Persistence;

public interface ISyncRunQueries
{
    /// <summary>Runs of the project, newest first (queued runs, which have not started, come first).</summary>
    Task<PagedResult<SyncRunDto>> ListAsync(Guid projectId, int page, int pageSize, CancellationToken ct);
}
