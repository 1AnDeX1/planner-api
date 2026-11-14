using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Planner.Application.Common;
using Planner.WebApi.Controllers;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.IntegrationTests.TestSupport;

public sealed record TestBody(string Name, int Count);

[AllowAnonymous]
[Route("test-errors")]
public sealed class TestErrorsController : ApiControllerBase
{
    [HttpGet("fail/{type}")]
    public IActionResult Fail(ErrorType type)
    {
        Result<int> result = type == ErrorType.Validation
            ? Error.Validation("validation.failed", new Dictionary<string, string[]> { ["name"] = ["required", "too_long"] })
            : new Error("x.y", type);

        return result.ToActionResult(this);
    }

    [HttpGet("ok")]
    public IActionResult Ok42() => Result.Success(42).ToActionResult(this);

    [HttpGet("no-content")]
    public IActionResult NoContentResult() => Result.Success().ToActionResult(this);

    [HttpGet("throw")]
    public IActionResult Throw() => throw new InvalidOperationException("sensitive internal detail");

    [HttpPost("body")]
    public IActionResult Body(TestBody body) => Ok(body);
}
