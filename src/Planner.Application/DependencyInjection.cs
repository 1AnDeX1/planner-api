using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Planner.Application.Common;
using Planner.Application.Common.Behaviors;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Meta;
using Planner.Application.Features.Projects;
using Planner.Application.Features.Sync;
using Planner.Domain.Forecasting.Engines;

namespace Planner.Application;

public static class DependencyInjection
{
    /// <summary>Registers all handlers and validators of this assembly and wraps the handlers in decorators.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.TryAddSingleton(TimeProvider.System);

        services.AddScoped<ConnectionUrlPolicy>();
        services.AddScoped<IConnectionInfoFactory, ConnectionInfoFactory>();
        services.AddScoped<ProjectDtoFactory>();
        services.AddScoped<ForecastDtoMapper>();
        services.AddScoped<ProjectTrackerResolver>();

        // The engine is a pure function without state: one instance serves every request. The configuration names it; an unknown name
        // stops the application (the options are validated at start by the host, and again here when the engine is first needed).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ForecastingOptions>, ForecastingOptionsValidator>());
        services.TryAddSingleton<IForecastEngine>(provider => ForecastEngineFactory.Create(provider.GetRequiredService<IOptions<ForecastingOptions>>().Value));

        // The import pipeline. A run is many transactions, so its handler is a plain service, not an ICommandHandler.
        services.AddScoped<IssueImporter>();
        services.AddScoped<RecomputeService>();
        services.AddScoped<SyncRunDispatcher>();
        services.AddScoped<IRecomputeRequester, RecomputeRequester>();
        services.AddScoped<RunSyncHandler>();

        services.AddValidatorsFromAssembly(assembly, ServiceLifetime.Scoped, includeInternalTypes: true);

        // Open generic decorators are excluded from the scan: only concrete handlers are registered here.
        services.Scan(scan => scan
            .FromAssemblies(assembly)
            .AddClasses(
                classes => classes
                    .AssignableToAny(typeof(ICommandHandler<,>), typeof(IQueryHandler<,>))
                    .Where(type => !type.IsGenericTypeDefinition),
                publicOnly: false)
            .AsImplementedInterfaces(IsHandlerInterface)
            .WithScopedLifetime());

        return services.AddHandlerDecorators();
    }

    private static bool IsHandlerInterface(Type type)
        => type.IsGenericType
           && type.GetGenericTypeDefinition() is var definition
           && (definition == typeof(ICommandHandler<,>) || definition == typeof(IQueryHandler<,>));
}
