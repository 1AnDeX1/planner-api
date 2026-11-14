namespace Planner.Application.Common;

/// <summary>
/// Marker for commands that must not run inside <see cref="IUnitOfWork"/>: their ports save changes themselves
/// (ASP.NET Identity, refresh tokens). The reason is that a failed login must persist the failed-attempt counter,
/// which a rollback would discard. This is the only exception to "handlers never call SaveChanges" (ADR 0004).
/// </summary>
public interface INonTransactionalCommand
{
}
