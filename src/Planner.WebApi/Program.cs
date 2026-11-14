using Planner.Application;
using Planner.Infrastructure;
using Planner.Infrastructure.Persistence;
using Planner.Infrastructure.Persistence.Seed;
using Planner.WebApi.Extensions;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.Middleware;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UsePlannerLogging();

// The build step that generates openapi/planner.v1.json starts this host without a database: it must not start a job server.
if (BuildTimeHost.IsGeneratingOpenApiDocument)
{
    builder.Configuration["Hangfire:ServerEnabled"] = "false";
}

// No "Server: Kestrel" header, and the largest request body of the server (an endpoint may lower it, see RequestBodyLimitMiddleware).
builder.WebHost.ConfigureKestrel((context, options) =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = (context.Configuration.GetValue<int?>("Http:MaxRequestBodyKb") ?? new HttpOptions().MaxRequestBodyKb) * 1024L;
});

// Composition root: the only place where WebApi touches Infrastructure.
builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration)
    .AddTrackerAdapters(builder.Configuration)
    .AddWebApi(builder.Configuration);

var app = builder.Build();

var configuration = app.Services.GetRequiredService<IConfiguration>();

// In Production an unsafe configuration stops the start, with every problem listed (the build step that writes the OpenAPI file has no secrets).
if (!BuildTimeHost.IsGeneratingOpenApiDocument)
{
    ProductionConfigValidator.EnsureValid(configuration, app.Environment, app.Logger);
}

// Order matters. Forwarded headers first, so that the address and scheme every later step sees are the client's (from known proxies only);
// then the security headers (they must reach every answer, errors and refusals included), then the correlation id, so that every later
// log event and error carries it. The rate limiter comes after authentication: it needs to know who is asking.
app.UsePlannerForwardedHeaders(configuration.GetSection(ForwardedHeadersSettings.SectionName).Get<ForwardedHeadersSettings>() ?? new ForwardedHeadersSettings());
app.UseMiddleware<SecurityHeadersMiddleware>();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UsePlannerRequestLogging();
app.UseExceptionHandler();
app.UseMiddleware<RequestBodyLimitMiddleware>();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapControllers();

// Liveness: always 200. Readiness: the checks tagged "ready" (database, migrations, job storage). Both are public: probes carry no token.
app.MapPlannerHealth();

// Before the first request is served (a no-op unless Database:MigrateOnStartup is true).
if (!BuildTimeHost.IsGeneratingOpenApiDocument)
{
    await app.Services.MigrateDatabaseIfEnabledAsync();

    // After the migrations: the demo data needs the tables. Refuses to start in Production (Seed:Demo is for demos only).
    await app.Services.SeedDemoDataIfEnabledAsync();

    // Then, only with Seed:DemoFeedback=true, the demo forecasts with their actual times (plan 12). Also refused in Production.
    await app.Services.SeedDemoFeedbackIfEnabledAsync();
}

app.Run();

// Entry point type for WebApplicationFactory in integration tests.
public partial class Program;
