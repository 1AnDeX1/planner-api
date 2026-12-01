using Microsoft.EntityFrameworkCore;
using Npgsql;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Projects;
using Planner.Application.Features.SprintPlans;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// Translates the database's answer to a race into the same error the use case would have returned had it seen the
/// other row: a duplicate that appeared between the check and the save, a connection that got its first project meanwhile.
/// </summary>
internal static class PersistenceConflicts
{
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";
    private const string SyncConflictCode = "sync.already_running";

    public static Error? From(DbUpdateException exception)
    {
        if (exception.InnerException is not PostgresException { ConstraintName: { } constraint } postgres)
        {
            return null;
        }

        return (postgres.SqlState, constraint) switch
        {
            (UniqueViolation, "ux_tracker_connection_owner_type_url") => Error.Conflict(CreateConnectionHandler.DuplicateCode),
            (UniqueViolation, "ux_project_connection_external_key") => Error.Conflict(CreateProjectHandler.AlreadyExistsCode),

            // Two runs of one project were queued at the same moment.
            (UniqueViolation, Configurations.SyncRunConfiguration.ActiveRunIndex) => Error.Conflict(SyncConflictCode),

            // Two plans of one name were saved at the same moment.
            (UniqueViolation, Configurations.SprintPlanConfiguration.NameIndex) => Error.Conflict(SprintPlanErrors.NameTakenCode),

            // One plan was changed twice at the same moment: the tasks of the other request are already there.
            (UniqueViolation, Configurations.SprintPlanItemConfiguration.KeyName or Configurations.SprintPlanItemConfiguration.PositionIndex)
                => Error.Conflict(CommonErrors.ConcurrencyConflictCode),

            // A connection row is deleted while a project still refers to it.
            (ForeignKeyViolation, "fk_project_tracker_connections_connection_id") => Error.Conflict(DeleteConnectionHandler.InUseCode),

            _ => null,
        };
    }
}
