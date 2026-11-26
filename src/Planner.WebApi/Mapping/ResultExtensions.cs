using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Planner.Application.Common;

namespace Planner.WebApi.Mapping;

public static class ResultExtensions
{
    /// <summary>Success becomes 204 No Content; a failure becomes a problem response.</summary>
    public static IActionResult ToActionResult(this Result result, ControllerBase controller)
        => result.IsSuccess ? controller.NoContent() : result.Error!.ToProblem(controller.HttpContext);

    /// <summary>Success becomes 200 OK with the value; a failure becomes a problem response.</summary>
    public static IActionResult ToActionResult<T>(this Result<T> result, ControllerBase controller)
        => result.IsSuccess ? controller.Ok(result.Value) : result.Error!.ToProblem(controller.HttpContext);

    /// <summary>Success becomes 201 Created with the value (no location: the resource has no address of its own); a failure becomes a problem response.</summary>
    public static IActionResult ToCreatedResult<T>(this Result<T> result, ControllerBase controller)
        => result.IsSuccess ? controller.StatusCode(StatusCodes.Status201Created, result.Value) : result.Error!.ToProblem(controller.HttpContext);

    /// <summary>Success becomes 201 Created with the value and a <c>Location</c> header pointing at the route that reads it; a failure becomes a problem response.</summary>
    public static IActionResult ToCreatedAtRouteResult<T>(this Result<T> result, ControllerBase controller, string routeName, Func<T, object> routeValues)
        => result.IsSuccess
            ? controller.CreatedAtRoute(routeName, routeValues(result.Value), result.Value)
            : result.Error!.ToProblem(controller.HttpContext);

    /// <summary>Success becomes 202 Accepted with the value (the work continues in the background); a failure becomes a problem response.</summary>
    public static IActionResult ToAcceptedResult<T>(this Result<T> result, ControllerBase controller)
        => result.IsSuccess ? controller.StatusCode(StatusCodes.Status202Accepted, result.Value) : result.Error!.ToProblem(controller.HttpContext);

    /// <summary>
    /// Validation 400, Unauthorized 401, Forbidden 403, NotFound 404, Conflict 409, ExternalService 502, Unexpected 500.
    /// The body is problem details with <c>code</c>, <c>traceId</c>, for validation <c>errors</c>, and the additional members of the error.
    /// </summary>
    public static ObjectResult ToProblem(this Error error, HttpContext httpContext)
    {
        var status = ProblemDetailsMapper.ToStatusCode(error.Type);
        var problem = ProblemDetailsMapper.Create(httpContext, status, error.Code, error.FieldErrors, error.Extensions);

        return new ObjectResult(problem)
        {
            StatusCode = status,
            ContentTypes = { ProblemDetailsMapper.ContentType },
        };
    }
}
