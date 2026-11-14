using FluentValidation;

namespace Planner.Application.Common.Behaviors;

/// <summary>Runs every <see cref="IValidator{T}"/> of the query before the handler; failures become validation.failed.</summary>
public sealed class ValidationQueryDecorator<TQuery, TResult>(
    IQueryHandler<TQuery, TResult> inner,
    IEnumerable<IValidator<TQuery>> validators) : IQueryHandler<TQuery, TResult>
    where TQuery : IQuery<TResult>
{
    private readonly IReadOnlyCollection<IValidator<TQuery>> _validators = validators.ToArray();

    public async Task<Result<TResult>> HandleAsync(TQuery query, CancellationToken ct)
    {
        var error = await RequestValidation.ValidateAsync(_validators, query, ct);
        return error is null ? await inner.HandleAsync(query, ct) : error;
    }
}
