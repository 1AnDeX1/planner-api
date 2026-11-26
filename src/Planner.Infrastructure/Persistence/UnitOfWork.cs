using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Planner.Application.Common;

namespace Planner.Infrastructure.Persistence;

/// <summary>
/// Transaction boundary of the commands: one EF transaction, one SaveChanges, commit only for a successful result.
/// A nested call joins the running transaction. Actions registered with <see cref="OnCommitted"/> run after the commit;
/// a failing action is logged and does not undo the commit.
/// </summary>
public sealed partial class UnitOfWork : IUnitOfWork
{
    public const string ConcurrencyConflictCode = CommonErrors.ConcurrencyConflictCode;

    private readonly AppDbContext _db;
    private readonly ILogger<UnitOfWork> _logger;

    public UnitOfWork(AppDbContext db, ILogger<UnitOfWork> logger)
    {
        _db = db;
        _logger = logger;
    }

    private readonly List<Func<CancellationToken, Task>> _afterCommit = [];

    public async Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> work, CancellationToken ct)
    {
        if (_db.Database.CurrentTransaction is not null)
        {
            return await work(ct);
        }

        Result<T> result;
        await using (var transaction = await _db.Database.BeginTransactionAsync(ct))
        {
            try
            {
                result = await work(ct);
                if (result.IsFailure)
                {
                    await transaction.RollbackAsync(ct);
                    Discard();
                    return result;
                }

                await _db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Someone changed the same aggregate meanwhile; leaving the scope without a commit rolls back.
                Discard();
                return Error.Conflict(ConcurrencyConflictCode);
            }
            catch (DbUpdateException ex) when (PersistenceConflicts.From(ex) is { } conflict)
            {
                // A race the use case could not see (a duplicate, or a project added to a connection after the check for projects).
                Discard();
                return conflict;
            }
            catch
            {
                Discard();
                throw;
            }
        }

        await RunAfterCommitAsync(ct);
        return result;
    }

    public async Task FlushAsync(CancellationToken ct)
    {
        if (_db.Database.CurrentTransaction is not null)
        {
            await _db.SaveChangesAsync(ct);
        }
    }

    public void OnCommitted(Func<CancellationToken, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _afterCommit.Add(action);
    }

    // The tracked entities no longer match the database after a rollback, so the context must not be reused with them.
    private void Discard()
    {
        _afterCommit.Clear();
        _db.ChangeTracker.Clear();
    }

    private async Task RunAfterCommitAsync(CancellationToken ct)
    {
        var actions = _afterCommit.ToArray();
        _afterCommit.Clear();

        foreach (var action in actions)
        {
            try
            {
                await action(ct);
            }
            catch (Exception ex)
            {
                LogOnCommittedFailed(_logger, ex);
            }
        }
    }

    [LoggerMessage(EventId = 200, Level = LogLevel.Error, Message = "An action registered with OnCommitted failed after the commit")]
    private static partial void LogOnCommittedFailed(ILogger logger, Exception exception);
}
