using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Planner.Application.Abstractions.Security;
using Planner.Application.Common;
using Planner.Application.Features.Auth;
using Planner.Domain.Common;
using Planner.Infrastructure.Persistence;

namespace Planner.Infrastructure.Identity;

/// <summary>
/// Access tokens: HS256 JWT with <c>sub</c>, <c>jti</c> and <c>name</c> (no roles). Refresh tokens: 32 random bytes, stored only
/// as a SHA-256 hash, rotated on every use. Reuse of a rotated token outside the grace window is treated as theft and
/// revokes every active token of the user (ADR 0004). Saves its own changes.
/// </summary>
public sealed class JwtTokenService : ITokenService
{
    private static readonly JsonWebTokenHandler _handler = new();

    private readonly IOptions<JwtOptions> _jwtOptions;
    private readonly IOptions<AuthOptions> _authOptions;
    private readonly AppDbContext _db;
    private readonly TimeProvider _timeProvider;

    public JwtTokenService(
        IOptions<JwtOptions> jwtOptions,
        IOptions<AuthOptions> authOptions,
        AppDbContext db,
        TimeProvider timeProvider)
    {
        _jwtOptions = jwtOptions;
        _authOptions = authOptions;
        _db = db;
        _timeProvider = timeProvider;
    }

    public AccessToken CreateAccessToken(UserInfo user)
    {
        var jwt = _jwtOptions.Value;
        var now = _timeProvider.GetUtcNow();
        var expiresAt = now.AddMinutes(jwt.AccessTokenMinutes);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Ids.New().ToString()),
                new Claim("name", user.DisplayName),
            ]),
            NotBefore = now.UtcDateTime,
            IssuedAt = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                SecurityAlgorithms.HmacSha256),
        };

        return new AccessToken(_handler.CreateToken(descriptor), expiresAt);
    }

    public async Task<IssuedRefreshToken> IssueRefreshTokenAsync(Guid userId, CancellationToken ct)
    {
        var (raw, token) = NewRefreshToken(userId);
        _db.RefreshTokens.Add(token);
        await _db.SaveChangesAsync(ct);
        return new IssuedRefreshToken(raw, token.ExpiresAt);
    }

    public async Task<Result<RotatedRefreshToken>> RotateRefreshTokenAsync(string rawValue, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var hash = Hash(rawValue);

        var current = await _db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (current is null)
        {
            return InvalidToken();
        }

        if (current.RevokedAt is { } revokedAt)
        {
            // A token that was rotated and is shown again after the grace window has leaked (or is being replayed).
            var grace = TimeSpan.FromSeconds(_authOptions.Value.RefreshReuseGraceSeconds);
            if (current.ReplacedById is not null && now - revokedAt > grace)
            {
                await RevokeAllAsync(current.UserId, now, ct);
            }

            return InvalidToken();
        }

        if (current.ExpiresAt <= now)
        {
            return InvalidToken();
        }

        // The successor is written first (the old row points at it), then the old token is claimed atomically:
        // of two concurrent refreshes exactly one wins, the other removes its successor and fails.
        var (raw, successor) = NewRefreshToken(current.UserId);
        _db.RefreshTokens.Add(successor);
        await _db.SaveChangesAsync(ct);

        var claimed = await _db.RefreshTokens
            .Where(t => t.Id == current.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(
                set => set.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.ReplacedById, successor.Id),
                ct);

        if (claimed == 0)
        {
            await _db.RefreshTokens.Where(t => t.Id == successor.Id).ExecuteDeleteAsync(ct);
            _db.Entry(successor).State = EntityState.Detached;
            return InvalidToken();
        }

        return new RotatedRefreshToken(current.UserId, raw, successor.ExpiresAt);
    }

    public async Task RevokeRefreshTokenAsync(string rawValue, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        var hash = Hash(rawValue);

        await _db.RefreshTokens
            .Where(t => t.TokenHash == hash && t.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), ct);
    }

    private Task<int> RevokeAllAsync(Guid userId, DateTimeOffset now, CancellationToken ct)
        => _db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, now), ct);

    private (string Raw, RefreshToken Token) NewRefreshToken(Guid userId)
    {
        var now = _timeProvider.GetUtcNow();
        var raw = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

        return (raw, new RefreshToken
        {
            Id = Ids.New(),
            UserId = userId,
            TokenHash = Hash(raw),
            CreatedAt = now,
            ExpiresAt = now.AddDays(_authOptions.Value.RefreshTokenDays),
        });
    }

    private static string Hash(string raw) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private static Error InvalidToken() => Error.Unauthorized(RefreshHandler.InvalidTokenCode);
}
