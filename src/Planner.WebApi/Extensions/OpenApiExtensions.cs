using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi;
using Planner.WebApi.Extensions.Hardening;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Extensions;

public static class OpenApiExtensions
{
    public const string DocumentName = "planner.v1";
    public const string ProblemDetailsSchema = "ProblemDetails";
    public const string BearerScheme = "bearer";

    /// <summary>
    /// Registers the <c>planner.v1</c> document. The build writes it to <c>openapi/planner.v1.json</c>
    /// (Microsoft.Extensions.ApiDescription.Server, see docs/adr/0002-openapi-generation.md).
    /// </summary>
    public static IServiceCollection AddPlannerOpenApi(this IServiceCollection services)
        => services.AddOpenApi(DocumentName, options =>
        {
            options.AddDocumentTransformer(AddInfoSecuritySchemeAndProblemSchema);
            options.AddOperationTransformer(AddProblemResponseAndSecurity);
            options.AddOperationTransformer(OpenApiExamples.Add);
            options.AddSchemaTransformer(DescribeDateTimeOffset);
            options.AddSchemaTransformer(DescribeEnum);
        });

    private static Task AddInfoSecuritySchemeAndProblemSchema(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo
        {
            Title = "Planner API",
            Version = "v1",
            Description = "Backend of Planner: forecasting of active task time from tracker history.",
        };

        document.Components ??= new OpenApiComponents();

        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "JWT access token: Authorization: Bearer <token>.",
        };

        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        document.Components.Schemas[ProblemDetailsSchema] = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = "RFC 9457 problem details. `code` is a stable machine-readable error code (docs/error-codes.md).",
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["type"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["title"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" },
                ["detail"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["instance"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["code"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Stable error code, e.g. `project.not_found`." },
                ["traceId"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Trace id for support and log correlation." },
                ["errors"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Description = "Validation errors: camelCase field name to error codes. Present for `validation.failed` only.",
                    AdditionalProperties = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array,
                        Items = new OpenApiSchema { Type = JsonSchemaType.String },
                    },
                },
            },
            Required = new HashSet<string> { "code", "traceId" },
        };

        return Task.CompletedTask;
    }

    // The custom UTC converter hides the CLR type from the schema generator, so describe it explicitly.
    private static Task DescribeDateTimeOffset(
        OpenApiSchema schema,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (context.JsonTypeInfo.Type == typeof(DateTimeOffset))
        {
            schema.Type = JsonSchemaType.String;
            schema.Format = "date-time";
        }

        return Task.CompletedTask;
    }

    // Enums travel as camelCase strings (contract C1); the generated schema lists the values but not the type.
    private static Task DescribeEnum(
        OpenApiSchema schema,
        OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        var type = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
        if (type.IsEnum)
        {
            schema.Type = JsonSchemaType.String;
        }

        return Task.CompletedTask;
    }

    private static Task AddProblemResponseAndSecurity(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        operation.Responses ??= new OpenApiResponses();

        // MVC advertises text/plain and text/json next to application/json for object results; the API speaks JSON only.
        foreach (var response in operation.Responses.Values.OfType<OpenApiResponse>())
        {
            response.Content?.Remove("text/plain");
            response.Content?.Remove("text/json");
        }

        // Requests are JSON only as well.
        if (operation.RequestBody is OpenApiRequestBody { Content: { } requestContent })
        {
            requestContent.Remove("text/json");
            requestContent.Remove("application/*+json");
        }

        operation.Responses["default"] = new OpenApiResponse
        {
            Description = "Error (problem details with a stable `code`).",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                [ProblemDetailsMapper.ContentType] = new()
                {
                    Schema = new OpenApiSchemaReference(ProblemDetailsSchema, context.Document),
                },
            },
        };

        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        var secured = metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any();
        if (secured)
        {
            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(BearerScheme, context.Document)] = [],
            });
        }

        // The answers an operation can give besides success, from what the code says about it. `default` stays as the catch-all.
        var parameters = context.Description.ParameterDescriptions;
        if (secured)
        {
            AddProblem(operation, context, "401", "Not signed in, or the access token is missing or expired (`auth.unauthorized`).");
        }

        if (operation.RequestBody is not null || parameters.Any(parameter => parameter.Source == BindingSource.Query))
        {
            AddProblem(operation, context, "400", "The request is not valid (`validation.failed`; `errors` names the fields and the codes).");
        }

        if (metadata.OfType<TeamLeadOnlyAttribute>().Any())
        {
            AddProblem(operation, context, "403", "Only a team lead of the project may do this (`project.team_lead_required`).");
        }

        if (parameters.Any(parameter => parameter.Source == BindingSource.Path))
        {
            AddProblem(operation, context, "404", "The resource does not exist or is not visible to you (`*.not_found`); a project you are not a member of does not exist for you.");
        }

        if (metadata.OfType<RequestBodyLimitAttribute>().Any())
        {
            AddProblem(operation, context, "413", "The body is larger than this operation accepts (`request.too_large`).");
        }

        if (metadata.OfType<EnableRateLimitingAttribute>().Any())
        {
            AddProblem(operation, context, "429", "Too many requests (`rate.limited`); the `Retry-After` header says in how many seconds to try again.");
        }

        return Task.CompletedTask;
    }

    private static void AddProblem(OpenApiOperation operation, OpenApiOperationTransformerContext context, string status, string description)
    {
        if (operation.Responses!.ContainsKey(status))
        {
            return;
        }

        operation.Responses[status] = new OpenApiResponse
        {
            Description = description,
            Content = new Dictionary<string, OpenApiMediaType>
            {
                [ProblemDetailsMapper.ContentType] = new()
                {
                    Schema = new OpenApiSchemaReference(ProblemDetailsSchema, context.Document),
                },
            },
        };
    }
}
