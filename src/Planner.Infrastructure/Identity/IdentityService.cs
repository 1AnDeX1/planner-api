using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Domain.Common;

namespace Planner.Infrastructure.Identity;

/// <summary>
/// Users on top of ASP.NET Identity (core only: no roles, no sign-in manager, no cookies). Identity saves its own changes,
/// so the failed-attempt counter survives a failed login. Nothing here logs a password, an email or a hash.
/// </summary>
public sealed partial class IdentityService(
    UserManager<ApplicationUser> users,
    TimeProvider timeProvider,
    ILogger<IdentityService> logger) : IIdentityService
{
    public const string EmailTakenCode = "auth.email_taken";
    public const string InvalidCredentialsCode = "auth.invalid_credentials";
    public const string LockedOutCode = "auth.locked_out";

    private static readonly PasswordHasher<ApplicationUser> Hasher = new();

    // A real hash computed once, so that "no such user" costs the same as "wrong password".
    private static readonly Lazy<string> DummyHash = new(() => Hasher.HashPassword(new ApplicationUser(), "dummy-password-for-timing"));

    public async Task<Result<UserInfo>> CreateUserAsync(string email, string password, string displayName, CancellationToken ct)
    {
        var user = new ApplicationUser
        {
            Id = Ids.New(),
            UserName = email,
            Email = email,
            DisplayName = displayName,
            IsActive = true,
            CreatedAt = timeProvider.GetUtcNow(),
        };

        IdentityResult created;
        try
        {
            created = await users.CreateAsync(user, password);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Two registrations of the same email raced past the duplicate check; the unique index decided.
            return Error.Conflict(EmailTakenCode);
        }

        return created.Succeeded ? ToInfo(user) : MapFailure(created.Errors);
    }

    public async Task<Result<UserInfo>> CheckPasswordAsync(string email, string password, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            Hasher.VerifyHashedPassword(new ApplicationUser(), DummyHash.Value, password);
            return Error.Unauthorized(InvalidCredentialsCode);
        }

        if (await users.IsLockedOutAsync(user))
        {
            return Error.Forbidden(LockedOutCode);
        }

        var passwordMatches = await users.CheckPasswordAsync(user, password);
        if (!user.IsActive)
        {
            // Same answer and same cost as a wrong password; a disabled account does not count failed attempts.
            return Error.Unauthorized(InvalidCredentialsCode);
        }

        if (!passwordMatches)
        {
            await users.AccessFailedAsync(user);
            return Error.Unauthorized(InvalidCredentialsCode);
        }

        await users.ResetAccessFailedCountAsync(user);
        user.LastLoginAt = timeProvider.GetUtcNow();
        await users.UpdateAsync(user);
        return ToInfo(user);
    }

    public async Task<UserInfo?> FindByIdAsync(Guid id, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id.ToString());
        return user is null ? null : ToInfo(user);
    }

    public async Task<UserInfo?> FindByEmailAsync(string normalizedEmail, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(normalizedEmail);
        return user is null ? null : ToInfo(user);
    }

    public async Task<IReadOnlyList<UserInfo>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var wanted = ids.ToArray();
        var found = await users.Users
            .AsNoTracking()
            .Where(user => wanted.Contains(user.Id))
            .ToListAsync(ct);

        return [.. found.Select(ToInfo)];
    }

    private Error MapFailure(IEnumerable<IdentityError> errors)
    {
        var codes = errors.Select(e => e.Code).ToArray();

        if (codes.Any(code => code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName)))
        {
            return Error.Conflict(EmailTakenCode);
        }

        var fields = new Dictionary<string, string[]>();
        if (codes.Contains(nameof(IdentityErrorDescriber.PasswordTooShort)))
        {
            fields["password"] = ["password_too_short"];
        }

        if (codes.Any(code => code is nameof(IdentityErrorDescriber.InvalidEmail) or nameof(IdentityErrorDescriber.InvalidUserName)))
        {
            fields["email"] = ["invalid_format"];
        }

        if (fields.Count > 0)
        {
            return Error.Validation("validation.failed", fields);
        }

        // Only the Identity error codes are logged: their descriptions can contain the email.
        LogUnexpectedFailure(logger, string.Join(", ", codes));
        return Error.Unexpected("unexpected");
    }

    private static UserInfo ToInfo(ApplicationUser user)
        => new(user.Id, user.Email ?? string.Empty, user.DisplayName, user.IsActive);

    [LoggerMessage(EventId = 300, Level = LogLevel.Error, Message = "Identity rejected a new user with codes: {Codes}")]
    private static partial void LogUnexpectedFailure(ILogger logger, string codes);
}
