using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.UnitTests.Fakes;

/// <summary>
/// In-memory identity port with the observable rules of the real one: unique email, 5 failures lock the account,
/// unknown/wrong/inactive all report the same code.
/// </summary>
internal sealed class FakeIdentityService : IIdentityService
{
    public const int MaxFailures = 5;

    private sealed class Account
    {
        public Account(UserInfo info, string password)
        {
            Info = info;
            Password = password;
        }

        public UserInfo Info { get; set; }

        public string Password { get; }

        public int Failures { get; set; }
    }

    private readonly Dictionary<string, Account> _byEmail = [];

    public List<string> CreatedEmails { get; } = [];

    public UserInfo AddUser(string email, string password, string displayName = "Ann", bool isActive = true)
    {
        var info = new UserInfo(Guid.NewGuid(), email, displayName, isActive);
        _byEmail[email] = new Account(info, password);
        return info;
    }

    public void Deactivate(Guid userId)
    {
        var account = _byEmail.Values.Single(a => a.Info.Id == userId);
        account.Info = account.Info with { IsActive = false };
    }

    public Task<Result<UserInfo>> CreateUserAsync(string email, string password, string displayName, CancellationToken ct)
    {
        if (_byEmail.ContainsKey(email))
        {
            return Task.FromResult<Result<UserInfo>>(Error.Conflict("auth.email_taken"));
        }

        CreatedEmails.Add(email);
        return Task.FromResult<Result<UserInfo>>(AddUser(email, password, displayName));
    }

    public Task<Result<UserInfo>> CheckPasswordAsync(string email, string password, CancellationToken ct)
    {
        if (!_byEmail.TryGetValue(email, out var account))
        {
            return Task.FromResult<Result<UserInfo>>(Error.Unauthorized("auth.invalid_credentials"));
        }

        if (account.Failures >= MaxFailures)
        {
            return Task.FromResult<Result<UserInfo>>(Error.Forbidden("auth.locked_out"));
        }

        if (!account.Info.IsActive || account.Password != password)
        {
            account.Failures++;
            return Task.FromResult<Result<UserInfo>>(Error.Unauthorized("auth.invalid_credentials"));
        }

        account.Failures = 0;
        return Task.FromResult<Result<UserInfo>>(account.Info);
    }

    public Task<UserInfo?> FindByIdAsync(Guid id, CancellationToken ct)
        => Task.FromResult(_byEmail.Values.SingleOrDefault(a => a.Info.Id == id)?.Info);

    /// <summary>The addresses the port was asked for: a test checks they arrive normalized.</summary>
    public List<string> EmailLookups { get; } = [];

    /// <summary>How many times <see cref="ListByIdsAsync"/> ran: a test checks there is one query, not one per member.</summary>
    public int ListByIdsCalls { get; private set; }

    public Task<UserInfo?> FindByEmailAsync(string normalizedEmail, CancellationToken ct)
    {
        EmailLookups.Add(normalizedEmail);
        return Task.FromResult(_byEmail.TryGetValue(normalizedEmail, out var account) ? account.Info : null);
    }

    public Task<IReadOnlyList<UserInfo>> ListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        ListByIdsCalls++;
        return Task.FromResult<IReadOnlyList<UserInfo>>([.. _byEmail.Values.Where(a => ids.Contains(a.Info.Id)).Select(a => a.Info)]);
    }
}
