using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Planner.WebApi.Extensions.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Planner.Application.Common;
using Planner.Application.Features.Issues;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.Controllers;

/// <summary>The usable issues of a project's history: finding one to add as an analog, and looking at one.</summary>
[Route("projects/{projectId:guid}/issues")]
public sealed class IssuesController : ApiControllerBase
{
    /// <summary>
    /// Finds usable issues whose key starts with <c>q</c> or whose name contains it (2 to 100 characters; <c>%</c>, <c>_</c> and <c>\</c> mean
    /// themselves). An exact key comes first, then keys that start with <c>q</c>, then the more similar names. At most <c>limit</c> (1 to 20, default 10).
    /// </summary>
    [EnableRateLimiting(RateLimitPolicies.Forecast)]
    [HttpGet("search", Name = "searchIssues")]
    [EndpointDescription("Finds usable issues (to add one as an analog) whose key starts with q or whose name contains it. q is 2 to 100 characters and is text, not a pattern. The exact key comes first, then keys that start with q, then the more similar names. limit is 1 to 20, 10 by default.")]
    [ProducesResponseType<IReadOnlyList<IssueSearchItemDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(
        Guid projectId,
        [FromServices] IQueryHandler<SearchIssuesQuery, IReadOnlyList<IssueSearchItemDto>> handler,
        CancellationToken ct,
        [FromQuery] string? q = null,
        [FromQuery] int? limit = null)
        => (await handler.HandleAsync(new SearchIssuesQuery(projectId, q, limit), ct)).ToActionResult(this);

    /// <summary>
    /// A usable issue of the project with its timeline of statuses (the role of each status is the one it has now). Never says who worked on it.
    /// </summary>
    [HttpGet("{issueId:guid}", Name = "getIssue")]
    [ProducesResponseType<IssueDetailsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(
        Guid projectId,
        Guid issueId,
        [FromServices] IQueryHandler<GetIssueQuery, IssueDetailsDto> handler,
        CancellationToken ct)
        => (await handler.HandleAsync(new GetIssueQuery(projectId, issueId), ct)).ToActionResult(this);
}
