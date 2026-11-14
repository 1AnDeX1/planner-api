using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Planner.WebApi.Controllers;

/// <summary>
/// Base for all API controllers. The <c>api/v1</c> prefix is added to every controller route by
/// <see cref="Extensions.ApiRoutePrefixConvention"/>, so derived controllers declare only their own segment.
/// Everything requires a signed-in user; an endpoint that must be public says so with <c>[AllowAnonymous]</c>.
/// The attribute only checks authentication: membership and roles are checked in the use cases.
/// </summary>
[ApiController]
[Authorize]
public abstract class ApiControllerBase : ControllerBase;
