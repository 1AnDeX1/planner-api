using FluentValidation;

namespace Planner.Application.Common.Behaviors;

/// <summary>Runs every <see cref="IValidator{T}"/> of the command before the handler; failures become validation.failed.</summary>
public sealed class ValidationCommandDecorator<TCommand, TResult> : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    private readonly ICommandHandler<TCommand, TResult> _inner;

    public ValidationCommandDecorator(
        ICommandHandler<TCommand, TResult> inner,
        IEnumerable<IValidator<TCommand>> validators)
    {
        _inner = inner;
        _validators = validators.ToArray();
    }

    private readonly IReadOnlyCollection<IValidator<TCommand>> _validators;

    public async Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken ct)
    {
        var error = await RequestValidation.ValidateAsync(_validators, command, ct);
        return error is null ? await _inner.HandleAsync(command, ct) : error;
    }
}
