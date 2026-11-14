using System.Security.Cryptography;
using System.Text;
using Planner.Domain.Common;

namespace Planner.Domain.Integrations;

/// <summary>
/// Pseudonymized person of a tracker: the only place that links data to a human. Holds no name and no email.
/// Anonymization is a change of this one row.
/// </summary>
public sealed class TrackerPerson : Entity
{
    public const string AnonymizedPrefix = "sha256:";

    private TrackerPerson()
    {
    }

    private TrackerPerson(Guid id, Guid connectionId, string externalAccountId, bool isBot, DateTimeOffset now) : base(id)
    {
        ConnectionId = connectionId;
        ExternalAccountId = externalAccountId;
        IsBot = isBot;
        IsActive = true;
        CreatedAt = now;
    }

    public Guid ConnectionId { get; private set; }

    public string ExternalAccountId { get; private set; } = string.Empty;

    public Guid? LinkedUserId { get; private set; }

    public bool IsBot { get; private set; }

    public bool IsActive { get; private set; }

    public DateTimeOffset? AnonymizedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static TrackerPerson Create(Guid connectionId, string externalAccountId, bool isBot, DateTimeOffset now)
    {
        Guard.NotEmpty(connectionId);
        Guard.NotEmpty(externalAccountId);
        return new TrackerPerson(Ids.New(), connectionId, externalAccountId, isBot, now);
    }

    public void LinkTo(Guid userId)
    {
        Guard.NotEmpty(userId);
        LinkedUserId = userId;
    }

    public void Unlink() => LinkedUserId = null;

    public void Deactivate() => IsActive = false;

    /// <summary>Replaces the account id with its hash and cuts every link to a system user. Idempotent.</summary>
    public void Anonymize(DateTimeOffset now)
    {
        if (AnonymizedAt is not null)
        {
            return;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(ExternalAccountId));
        ExternalAccountId = AnonymizedPrefix + Convert.ToHexStringLower(hash);
        LinkedUserId = null;
        IsActive = false;
        AnonymizedAt = now;
    }
}
