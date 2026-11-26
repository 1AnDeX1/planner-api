using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Planner.Application.Common;

namespace Planner.WebApi.Mapping;

/// <summary>
/// Builds RFC 9457 problem details carrying the extensions <c>code</c>, <c>traceId</c>, (validation) <c>errors</c> and the additional
/// members an error brings along (<see cref="Error.Extensions"/>).
/// </summary>
public static class ProblemDetailsMapper
{
    public const string ContentType = "application/problem+json";

    public static ProblemDetails Create(
        HttpContext httpContext,
        int status,
        string code,
        IReadOnlyDictionary<string, string[]>? errors = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
    {
        var problem = new ProblemDetails
        {
            Type = "about:blank",
            Title = ReasonPhrases.GetReasonPhrase(status),
            Status = status,
        };

        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
        if (errors is { Count: > 0 })
        {
            problem.Extensions["errors"] = errors;
        }

        // The members above are the contract of every problem: an additional one never replaces them.
        foreach (var (name, value) in extensions ?? new Dictionary<string, object?>())
        {
            problem.Extensions.TryAdd(name, value);
        }

        return problem;
    }

    public static int ToStatusCode(ErrorType type) => type switch
    {
        ErrorType.Validation => StatusCodes.Status400BadRequest,
        ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
        ErrorType.Forbidden => StatusCodes.Status403Forbidden,
        ErrorType.NotFound => StatusCodes.Status404NotFound,
        ErrorType.Conflict => StatusCodes.Status409Conflict,
        ErrorType.ExternalService => StatusCodes.Status502BadGateway,
        ErrorType.Unexpected => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status500InternalServerError,
    };
}
