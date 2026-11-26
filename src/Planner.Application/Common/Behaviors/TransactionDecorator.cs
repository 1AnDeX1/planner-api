namespace Planner.Application.Common.Behaviors;

/// <summary>
/// Wraps a command handler in <see cref="IUnitOfWork.ExecuteAsync{T}"/>: a failed result rolls the transaction back.
/// Handlers never call SaveChanges themselves. Applies to commands only; commands marked with
/// <see cref="INonTransactionalCommand"/> pass through untouched.
/// </summary>
public sealed class TransactionDecorator<TCommand, TResult> : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    private readonly ICommandHandler<TCommand, TResult> _inner;
    private readonly IUnitOfWork _unitOfWork;

    public TransactionDecorator(ICommandHandler<TCommand, TResult> inner, IUnitOfWork unitOfWork)
    {
        _inner = inner;
        _unitOfWork = unitOfWork;
    }

    public Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken ct)
        => command is INonTransactionalCommand
            ? _inner.HandleAsync(command, ct)
            : _unitOfWork.ExecuteAsync(token => _inner.HandleAsync(command, token), ct);
}
