using Microsoft.EntityFrameworkCore;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Audit;

namespace Planner.Infrastructure.Persistence.Queries;

/// <summary>
/// The audit log of one project, white-listed by action in the query itself (so a private entry never leaves the database).
/// Served by <c>ix_audit_log_project_id_at</c>. The authors of a page are fetched with one more query.
/// </summary>
public sealed class AuditQueries : IAuditQueries
{
    private readonly AppDbContext _db;

    public AuditQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<PagedResult<AuditEntryDto>> ListAsync(
        Guid projectId,
        IReadOnlyCollection<string> actions,
        string? action,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken ct)
    {
        var visible = actions.ToArray();

        var entries = _db.AuditLog.AsNoTracking().Where(entry => entry.ProjectId == projectId && visible.Contains(entry.Action));
        if (action is not null)
        {
            entries = entries.Where(entry => entry.Action == action);
        }

        if (from is { } start)
        {
            entries = entries.Where(entry => entry.At >= start);
        }

        if (to is { } end)
        {
            entries = entries.Where(entry => entry.At < end);
        }

        var total = await entries.CountAsync(ct);

        var rows = await entries
            .OrderByDescending(entry => entry.At)
            .ThenByDescending(entry => entry.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var userIds = rows.Where(row => row.UserId is not null).Select(row => row.UserId!.Value).Distinct().ToArray();
        var names = userIds.Length == 0
            ? []
            : await _db.Users.AsNoTracking()
                .Where(user => userIds.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.DisplayName, ct);

        var items = rows
            .Select(row => new AuditEntryDto(
                row.Id,
                row.At,
                row.Action,
                row.TargetType,
                row.TargetId,
                row.UserId is { } userId && names.TryGetValue(userId, out var name) ? new AuditActorDto(userId, name) : null,
                row.Details))
            .ToArray();

        return new PagedResult<AuditEntryDto>(items, page, pageSize, total);
    }
}
