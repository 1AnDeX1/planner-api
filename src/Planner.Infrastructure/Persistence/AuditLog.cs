using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Auditing;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// Adds the entry to the same <see cref="AppDbContext"/> as the command, so it is saved (or rolled back) with it.
/// Commands without a transaction must not use it.
/// </summary>
public sealed class AuditLog : IAuditLog
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly ICorrelationContext _correlation;
    private readonly TimeProvider _timeProvider;

    public AuditLog(
        AppDbContext db,
        ICurrentUser currentUser,
        ICorrelationContext correlation,
        TimeProvider timeProvider)
    {
        _db = db;
        _currentUser = currentUser;
        _correlation = correlation;
        _timeProvider = timeProvider;
    }

    public void Record(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        _db.AuditLog.Add(AuditEntry.Create(
            _timeProvider.GetUtcNow(),
            _currentUser.UserId,
            record.ProjectId,
            record.Action,
            record.TargetType,
            record.TargetId,
            record.Details,
            _correlation.CorrelationId));
    }
}
