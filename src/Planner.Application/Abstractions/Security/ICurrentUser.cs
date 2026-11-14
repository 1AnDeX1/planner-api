namespace Planner.Application.Abstractions.Security;

/// <summary>The caller of the current request. Implemented by the host from the access token.</summary>
public interface ICurrentUser
{
    Guid? UserId { get; }

    bool IsAuthenticated { get; }

    /// <summary>The user id; throws when nobody is authenticated (a programming error behind an authorized endpoint).</summary>
    Guid RequireUserId();
}
