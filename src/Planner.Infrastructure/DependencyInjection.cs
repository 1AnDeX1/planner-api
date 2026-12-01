using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Forecasting;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Security;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Auth;
using Planner.Application.Features.Meta;
using Planner.Application.Features.Projects;
using Planner.Application.Features.Sync;
using Planner.Infrastructure.BackgroundJobs;
using Planner.Infrastructure.Forecasting;
using Planner.Infrastructure.Forecasting.Anthropic;
using Planner.Infrastructure.Identity;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Queries;
using Planner.Infrastructure.Persistence.Repositories;
using Planner.Infrastructure.Persistence.Seed;
using Planner.Infrastructure.Security;
using Planner.Infrastructure.Trackers;

namespace Planner.Infrastructure;

public static class DependencyInjection
{
    public const string DataProtectionKeysPathKey = "DataProtection:KeysPath";
    public const string DefaultDataProtectionKeysPath = "/keys";

    private static readonly TimeSpan HealthCheckTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Registers persistence, identity, tokens, secret protection and the options of this layer. Nothing is validated or
    /// opened here: configuration is read when a service is first resolved, so that the OpenAPI build step can create the host.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);

        services.AddOptions<AuthOptions>().Bind(configuration.GetSection(AuthOptions.SectionName));
        services.AddOptions<ForecastingOptions>().Bind(configuration.GetSection(ForecastingOptions.SectionName));
        services.AddOptions<TrackersOptions>().Bind(configuration.GetSection(TrackersOptions.SectionName));
        services.AddOptions<ReadinessOptions>().Bind(configuration.GetSection(ReadinessOptions.SectionName));
        services.AddOptions<SyncOptions>().Bind(configuration.GetSection(SyncOptions.SectionName));
        services.AddOptions<HangfireOptions>().Bind(configuration.GetSection(HangfireOptions.SectionName));
        services.AddOptions<CleanupOptions>().Bind(configuration.GetSection(CleanupOptions.SectionName));
        services.AddOptions<DemoSeedOptions>().Bind(configuration.GetSection(DemoSeedOptions.SectionName));
        // Validated when first used; the host decides whether to also validate at start (see the WebApi composition root).
        services.AddOptions<JwtOptions>().Bind(configuration.GetSection(JwtOptions.SectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>());

        services.AddDbContext<AppDbContext>((provider, options) =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString(PersistenceConfiguration.ConnectionStringName)
                ?? throw new InvalidOperationException($"ConnectionStrings:{PersistenceConfiguration.ConnectionStringName} is not configured.");
            options.ConfigureCore(connectionString);
        });

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<ITrackerConnectionRepository, TrackerConnectionRepository>();
        services.AddScoped<IIssueRepository, IssueRepository>();
        services.AddScoped<ISyncRunRepository, SyncRunRepository>();
        services.AddScoped<ITrackerPersonRepository, TrackerPersonRepository>();
        services.AddScoped<IPredictionRepository, PredictionRepository>();
        services.AddScoped<ISprintPlanRepository, SprintPlanRepository>();
        services.AddScoped<ISprintPlanQueries, SprintPlanQueries>();
        services.AddScoped<IMeQueries, MeQueries>();
        services.AddScoped<IConnectionQueries, ConnectionQueries>();
        services.AddScoped<IProjectQueries, ProjectQueries>();
        services.AddScoped<IProjectReadinessProvider, ProjectReadinessProvider>();
        services.AddScoped<IImportQueries, ImportQueries>();
        services.AddScoped<IDataQualityQueries, DataQualityQueries>();
        services.AddScoped<IFacetsQueries, FacetsQueries>();
        services.AddScoped<ISyncRunQueries, SyncRunQueries>();
        services.AddScoped<ISyncScheduleQueries, SyncScheduleQueries>();
        services.AddScoped<IAuditQueries, AuditQueries>();
        services.AddScoped<IPredictionQueries, PredictionQueries>();
        services.AddScoped<IIssueQueries, IssueQueries>();
        services.AddScoped<IPredictionFeedback, PredictionFeedback>();
        services.AddScoped<IConceptIndexStore, ConceptIndexStore>();
        services.AddScoped<IAccuracyQueries, AccuracyQueries>();
        services.AddScoped<ITrackerLinkQueries, TrackerLinkQueries>();
        services.AddScoped<IProjectAccess, ProjectAccess>();
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<IBackgroundActor, BackgroundActor>();
        services.AddScoped<DemoSeeder>();
        services.AddScoped<DemoFeedbackSeeder>();

        // The clock: the system's, unless Seed:DemoFeedback is on, when the demo seed needs to move "now" (plan 12). Decided when the clock is
        // first asked for, not here: the configuration of a test host is only complete after the host is built. Without the flag this is
        // exactly TimeProvider.System, as before.
        // Only the plain system clock is replaced: a clock somebody registered on purpose (a test's fake one) is left as it is.
        var registered = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(TimeProvider));
        if (registered is null || ReferenceEquals(registered.ImplementationInstance, TimeProvider.System))
        {
            if (registered is not null)
            {
                services.Remove(registered);
            }

            services.AddSingleton<DemoClock>();
            services.AddSingleton<TimeProvider>(provider =>
                provider.GetRequiredService<IConfiguration>().GetValue<bool>($"{DemoSeedOptions.SectionName}:{nameof(DemoSeedOptions.DemoFeedback)}")
                    ? provider.GetRequiredService<DemoClock>()
                    : TimeProvider.System);
        }

        // The history of a project for forecasts, cached in memory by (project, index_version). It is a singleton that opens a scope of its own
        // for every load, and it is registered under both names so that tests (and diagnostics) can reach the cache counters.
        services.AddMemoryCache();
        services.AddSingleton<CachedHistoryProvider>();
        services.AddSingleton<IHistoryProvider>(provider => provider.GetRequiredService<CachedHistoryProvider>());

        // The model of clusters built from that history (plan 14): lazily, once per (project, version, parameters, text mode).
        services.AddSingleton<CachedForecastModelProvider>();
        services.AddSingleton<IForecastModelProvider>(provider => provider.GetRequiredService<CachedForecastModelProvider>());

        // The concepts of the mode claude (plan 14, stage C): the service is reached through a typed HttpClient with no SDK. The key is read only
        // from the environment or user secrets (Anthropic__ApiKey); without it the mode is not available.
        services.AddOptions<AnthropicOptions>().Bind(configuration.GetSection(AnthropicOptions.SectionName));
        services.AddHttpClient<ITextConceptExtractor, ClaudeConceptExtractor>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<AnthropicOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");

            // The time of a request is limited by the extractor itself (on the injected clock), not by the client.
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        services.AddBackgroundJobs();

        // Identity core only: users, passwords, lockout. No roles, no SignInManager, no Identity cookies.
        services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 10;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<AppDbContext>();

        services.AddScoped<IIdentityService, IdentityService>();
        services.AddScoped<ITokenService, JwtTokenService>();

        AddSecretProtection(services);
        // Adapters are registered by the composition root (only the ones that are enabled); the factory collects them.
        services.AddSingleton<ITrackerAdapterFactory, TrackerAdapterFactory>();
        services.AddSingleton<ITrackerIssueCreatorFactory, TrackerIssueCreatorFactory>();
        services.AddSingleton<ITrackerCatalog, TrackerCatalog>();

        // Readiness: the database answers and is migrated, and the job storage answers. A probe that hangs is a failed probe.
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>(DatabaseHealthCheck.Name, tags: [DatabaseHealthCheck.ReadyTag], timeout: HealthCheckTimeout)
            .AddCheck<HangfireStorageHealthCheck>(HangfireStorageHealthCheck.Name, tags: [DatabaseHealthCheck.ReadyTag], timeout: HealthCheckTimeout);

        return services;
    }

    private static void AddSecretProtection(IServiceCollection services)
    {
        services.AddDataProtection().SetApplicationName("Planner");

        // The key ring directory is resolved and created on first use, not while services are registered.
        services.AddOptions<KeyManagementOptions>().Configure<IConfiguration, ILoggerFactory>((options, configuration, loggerFactory) =>
        {
            var path = configuration[DataProtectionKeysPathKey];
            if (string.IsNullOrWhiteSpace(path))
            {
                path = DefaultDataProtectionKeysPath;
            }

            var directory = Directory.CreateDirectory(path);
            options.XmlRepository = new FileSystemXmlRepository(directory, loggerFactory);
        });

        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
    }
}
