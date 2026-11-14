namespace Planner.Application.Common.Behaviors;

/// <summary>
/// Wraps a command handler in <see cref="IUnitOfWork.ExecuteAsync{T}"/>: a failed result rolls the transaction back.
/// Handlers never call SaveChanges themselves. Applies to commands only; commands marked with
/// <see cref="INonTransactionalCommand"/> pass through untouched.
/// </summary>
public sealed class TransactionDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    IUnitOfWork unitOfWork) : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken ct)
        => command is INonTransactionalCommand
            ? inner.HandleAsync(command, ct)
            : unitOfWork.ExecuteAsync(token => inner.HandleAsync(command, token), ct);
}
