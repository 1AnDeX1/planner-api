namespace Planner.Application.Abstractions.Security;

/// <summary>
/// On whose behalf code without an HTTP request (the demo seeder) acts. Scoped. The host's <see cref="ICurrentUser"/> takes the
/// user from the request and, when there is none, from here. Background jobs do not impersonate anybody.
/// </summary>
public interface IBackgroundActor
{
    Guid? UserId { get; }

    /// <summary>Acts as <paramref name="userId"/> until the returned scope is disposed.</summary>
    IDisposable Impersonate(Guid userId);
}
