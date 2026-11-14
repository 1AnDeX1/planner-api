using Planner.Application.Common;
using Planner.Application.Features.Audit;

namespace Planner.Application.Abstractions.Persistence;

/// <summary>Read side of the audit log of a project.</summary>
public interface IAuditQueries
{
    /// <summary>
    /// The entries of the project whose action is in <paramref name="actions"/> (the caller's white list), newest first
    /// (<c>at DESC, id DESC</c>), optionally narrowed to one action and to <c>[from, to)</c>. The author is looked up by one join (no N+1).
    /// </summary>
    Task<PagedResult<AuditEntryDto>> ListAsync(
        Guid projectId,
        IReadOnlyCollection<string> actions,
        string? action,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken ct);
}
