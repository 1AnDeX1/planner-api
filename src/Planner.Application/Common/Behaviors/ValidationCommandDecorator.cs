using FluentValidation;

namespace Planner.Application.Common.Behaviors;

/// <summary>Runs every <see cref="IValidator{T}"/> of the command before the handler; failures become validation.failed.</summary>
public sealed class ValidationCommandDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    IEnumerable<IValidator<TCommand>> validators) : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    private readonly IReadOnlyCollection<IValidator<TCommand>> _validators = validators.ToArray();

    public async Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken ct)
    {
        var error = await RequestValidation.ValidateAsync(_validators, command, ct);
        return error is null ? await inner.HandleAsync(command, ct) : error;
    }
}
