using Microsoft.Extensions.DependencyInjection;

namespace Planner.Application.Common.Behaviors;

public static class HandlerDecoratorRegistration
{
    /// <summary>
    /// Applies the decorators to every registered handler. Scrutor wraps the previous registration, so the decorator
    /// applied last is the outermost: logging, then validation, then transaction (commands only), then the handler.
    /// </summary>
    public static IServiceCollection AddHandlerDecorators(this IServiceCollection services)
    {
        // TryDecorate: it is not an error when no handler of that kind is registered yet.
        services.TryDecorate(typeof(ICommandHandler<,>), typeof(TransactionDecorator<,>));

        services.TryDecorate(typeof(ICommandHandler<,>), typeof(ValidationCommandDecorator<,>));
        services.TryDecorate(typeof(IQueryHandler<,>), typeof(ValidationQueryDecorator<,>));

        services.TryDecorate(typeof(ICommandHandler<,>), typeof(LoggingCommandDecorator<,>));
        services.TryDecorate(typeof(IQueryHandler<,>), typeof(LoggingQueryDecorator<,>));

        return services;
    }
}
