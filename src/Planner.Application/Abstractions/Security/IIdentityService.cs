using Planner.Application.Common;

namespace Planner.Application.Abstractions.Security;

public sealed record UserInfo(Guid Id, string Email, string DisplayName, bool IsActive);

/// <summary>
/// User accounts. Implementations save their changes themselves (see <see cref="INonTransactionalCommand"/>).
/// </summary>
public interface IIdentityService
{
    /// <summary>Creates a user. <c>auth.email_taken</c> (Conflict) when the email is registered; weak input is a validation error.</summary>
    Task<Result<UserInfo>> CreateUserAsync(string email, string password, string displayName, CancellationToken ct);

    /// <summary>
    /// Verifies the password. Unknown user, wrong password and inactive user all give <c>auth.invalid_credentials</c>;
    /// a locked account gives <c>auth.locked_out</c>. Counts failed attempts and records the time of a successful login.
    /// </summary>
    Task<Result<UserInfo>> CheckPasswordAsync(string email, string password, CancellationToken ct);

    Task<UserInfo?> FindByIdAsync(Guid id, CancellationToken ct);

    /// <summary>The user with this address, or null. <paramref name="normalizedEmail"/> is already trimmed and lower-cased by the caller.</summary>
    Task<UserInfo?> FindByEmailAsync(string normalizedEmail, CancellationToken ct);

    /// <summary>The users with these ids in one query (unknown ids are left out; the order is not specified).</summary>
    Task<IReadOnlyList<UserInfo>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);
}
