using Planner.Application.Abstractions.Security;
using Planner.Application.Common;

namespace Planner.Application.UnitTests.Fakes;

internal sealed class FakeTokenService : ITokenService
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<string, Guid> _activeRefreshTokens = [];
    private int _counter;

    public List<string> Revoked { get; } = [];

    public IReadOnlyCollection<string> ActiveTokens => _activeRefreshTokens.Keys;

    public AccessToken CreateAccessToken(UserInfo user) => new($"access-for-{user.Id}", Now.AddMinutes(15));

    public Task<IssuedRefreshToken> IssueRefreshTokenAsync(Guid userId, CancellationToken ct)
    {
        var raw = $"refresh-{++_counter}";
        _activeRefreshTokens[raw] = userId;
        return Task.FromResult(new IssuedRefreshToken(raw, Now.AddDays(14)));
    }

    public Task<Result<RotatedRefreshToken>> RotateRefreshTokenAsync(string rawValue, CancellationToken ct)
    {
        if (!_activeRefreshTokens.Remove(rawValue, out var userId))
        {
            return Task.FromResult<Result<RotatedRefreshToken>>(Error.Unauthorized("auth.invalid_refresh_token"));
        }

        var next = $"refresh-{++_counter}";
        _activeRefreshTokens[next] = userId;
        return Task.FromResult<Result<RotatedRefreshToken>>(new RotatedRefreshToken(userId, next, Now.AddDays(14)));
    }

    public Task RevokeRefreshTokenAsync(string rawValue, CancellationToken ct)
    {
        Revoked.Add(rawValue);
        _activeRefreshTokens.Remove(rawValue);
        return Task.CompletedTask;
    }
}
