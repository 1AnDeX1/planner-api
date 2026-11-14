namespace Planner.Infrastructure.Identity;

/// <summary>A refresh token as stored: only the SHA-256 hash of the value ever reaches the database.</summary>
public sealed class RefreshToken
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>Lower-case hex SHA-256 of the raw token.</summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>The token that replaced this one when it was rotated; null if it was revoked in another way.</summary>
    public Guid? ReplacedById { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
