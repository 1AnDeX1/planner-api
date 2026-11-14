namespace Planner.Application.Common;

/// <summary>Transaction boundary for commands. Implemented in Infrastructure.</summary>
public interface IUnitOfWork
{
    /// <summary>Runs <paramref name="work"/> in a transaction: commits on success, rolls back on a failed result or exception.</summary>
    Task<Result<T>> ExecuteAsync<T>(Func<CancellationToken, Task<Result<T>>> work, CancellationToken ct);

    /// <summary>
    /// Writes the pending changes to the database inside the running transaction, without committing. For the rare case where a step
    /// needs a row that an earlier step created (a raw SQL upsert that refers to a new issue). Outside a transaction it does nothing.
    /// </summary>
    Task FlushAsync(CancellationToken ct);

    /// <summary>Registers an action that runs AFTER a successful commit (e.g. enqueueing a background job).</summary>
    void OnCommitted(Func<CancellationToken, Task> action);
}
