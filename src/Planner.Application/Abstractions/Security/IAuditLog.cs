namespace Planner.Application.Abstractions.Security;

/// <summary>What happened; time, user and correlation id are added by the implementation.</summary>
public sealed record AuditRecord(
    string Action,
    Guid? ProjectId,
    string TargetType,
    string? TargetId = null,
    IReadOnlyDictionary<string, object?>? Details = null);

/// <summary>
/// Append-only audit log. A record joins the current transaction and is saved with it, so a rolled-back command leaves no trace.
/// Details never contain personal data or secrets.
/// </summary>
public interface IAuditLog
{
    void Record(AuditRecord record);
}
