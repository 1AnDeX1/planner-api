using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Planner.Application.Common;
using Planner.Application.Features.Meta;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.Extensions.RateLimiting;
using Planner.WebApi.Mapping;
using Planner.WebApi.Middleware;

namespace Planner.WebApi.Extensions;

public static class WebApiServiceCollectionExtensions
{
    public const string CorsAllowedOriginsKey = "Cors:AllowedOrigins";

    private static readonly string[] InvalidFormat = ["invalid_format"];

    /// <summary>Presentation-layer services: controllers, JSON, problem details, CORS, health, OpenAPI.</summary>
    public static IServiceCollection AddWebApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.ConfigureApiDefaults());

        services
            .AddControllers(options =>
            {
                options.Conventions.Add(new ApiRoutePrefixConvention(ApiRoutePrefixConvention.V1));

                // A missing field must reach the validators (which answer with the code "required"),
                // not be rejected by MVC as a generic binding error.
                options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            })
            .AddJsonOptions(options => options.JsonSerializerOptions.ConfigureApiDefaults())
            .ConfigureApiBehaviorOptions(options =>
                options.InvalidModelStateResponseFactory = context => InvalidModelState(context));

        services.AddExceptionHandler<GlobalExceptionHandler>();
        services.AddProblemDetails();

        var allowedOrigins = configuration.GetSection(CorsAllowedOriginsKey).Get<string[]>() ?? [];
        services.AddCors(options => options.AddDefaultPolicy(policy =>
        {
            if (allowedOrigins.Length > 0)
            {
                policy.WithOrigins(allowedOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials()
                    .WithExposedHeaders(CorrelationIdMiddleware.HeaderName);
            }
        }));

        services.AddPlannerAuthentication();

        // Hardening (plan 11): limits per client and the largest request body. Read when first used, so late configuration is honoured.
        services.AddPlannerRateLimiting();
        services.AddOptions<HttpOptions>().BindConfiguration(HttpOptions.SectionName);

        // An engine that does not exist or a threshold out of range stops the application at start, not at the first forecast.
        services.AddOptions<ForecastingOptions>().ValidateOnStart();

        // The readiness check ("ready" tag) is added by Infrastructure; liveness needs none.
        services.AddHealthChecks();

        services.AddPlannerOpenApi();

        return services;
    }

    // Binding failures (malformed JSON, wrong types) use the same format as validation errors; values are codes, not texts.
    private static ObjectResult InvalidModelState(ActionContext context)
    {
        var fields = context.ModelState
            .Where(entry => entry.Value is { Errors.Count: > 0 })
            .ToDictionary(
                entry => string.Join('.', NormalizeKey(entry.Key).Split('.').Select(JsonNamingPolicy.CamelCase.ConvertName)),
                _ => InvalidFormat);

        return Error.Validation("validation.failed", fields).ToProblem(context.HttpContext);
    }

    // System.Text.Json reports paths as "$.field"; MVC uses "Field".
    private static string NormalizeKey(string key) => key.StartsWith("$.", StringComparison.Ordinal) ? key[2..] : key == "$" ? string.Empty : key;
}
