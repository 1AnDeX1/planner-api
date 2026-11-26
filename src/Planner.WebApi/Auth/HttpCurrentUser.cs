using Planner.Application.Abstractions.Security;

namespace Planner.WebApi.Auth;

/// <summary>
/// The caller as described by the validated access token: the user id is its <c>sub</c> claim. Code that runs without a request
/// (the demo seeder) acts as whoever <see cref="IBackgroundActor"/> says; a background job has no actor and is not authenticated.
/// </summary>
public sealed class HttpCurrentUser : ICurrentUser
{
    private const string _subjectClaim = "sub";

    private readonly IHttpContextAccessor _accessor;
    private readonly IBackgroundActor _background;

    public HttpCurrentUser(IHttpContextAccessor accessor, IBackgroundActor background)
    {
        _accessor = accessor;
        _background = background;
    }

    public Guid? UserId
    {
        get
        {
            if (_accessor.HttpContext is not { } context)
            {
                return _background.UserId;
            }

            var subject = context.User.FindFirst(_subjectClaim)?.Value;
            return Guid.TryParse(subject, out var id) ? id : null;
        }
    }

    public bool IsAuthenticated
        => _accessor.HttpContext is { } context
            ? context.User.Identity?.IsAuthenticated == true && UserId is not null
            : _background.UserId is not null;

    public Guid RequireUserId()
        => UserId is { } id && IsAuthenticated
            ? id
            : throw new InvalidOperationException("The request is not authenticated.");
}
