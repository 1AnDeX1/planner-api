using System.Globalization;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;
using Planner.WebApi.Logging;

namespace Planner.WebApi.Extensions;

public static class LoggingExtensions
{
    /// <summary>
    /// Serilog to the console: human-readable in Development, compact JSON elsewhere. Levels come from the
    /// <c>Serilog</c> configuration section. Sensitive properties are masked last, after all other enrichers.
    /// The logger belongs to the host and is not assigned to the static <c>Log.Logger</c>: two hosts in one process (parallel
    /// integration tests) would otherwise overwrite each other's logger and receive each other's events.
    /// </summary>
    public static IHostBuilder UsePlannerLogging(this IHostBuilder host)
        => host.UseSerilog((context, services, configuration) =>
        {
            configuration
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .Enrich.WithMachineName()
                .Enrich.With<SensitiveDataMaskingEnricher>();

            if (context.HostingEnvironment.IsDevelopment())
            {
                configuration.WriteTo.Console(
                    outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {Message:lj}{NewLine}{Exception}",
                    formatProvider: CultureInfo.InvariantCulture);
            }
            else
            {
                configuration.WriteTo.Console(new CompactJsonFormatter());
            }
        }, preserveStaticLogger: true);

    /// <summary>Request logging with health probes excluded (logged at Verbose, i.e. below the minimum level).</summary>
    public static IApplicationBuilder UsePlannerRequestLogging(this IApplicationBuilder app)
        => app.UseSerilogRequestLogging(options =>
        {
            // Without this the middleware writes to the static Log.Logger, which is not the host's logger.
            options.Logger = app.ApplicationServices.GetRequiredService<Serilog.ILogger>();

            options.GetLevel = (httpContext, _, exception) =>
                httpContext.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Verbose
                : exception is not null || httpContext.Response.StatusCode >= StatusCodes.Status500InternalServerError ? LogEventLevel.Error
                : LogEventLevel.Information;
        });
}
