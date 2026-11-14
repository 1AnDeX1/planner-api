using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// Adds the entry to the same <see cref="AppDbContext"/> as the command, so it is saved (or rolled back) with it.
/// Commands without a transaction must not use it.
/// </summary>
public sealed class AuditLog(
    AppDbContext db,
    ICurrentUser currentUser,
    ICorrelationContext correlation,
    TimeProvider timeProvider) : IAuditLog
{
    public void Record(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        db.AuditLog.Add(AuditEntry.Create(
            timeProvider.GetUtcNow(),
            currentUser.UserId,
            record.ProjectId,
            record.Action,
            record.TargetType,
            record.TargetId,
            record.Details,
            correlation.CorrelationId));
    }
}
