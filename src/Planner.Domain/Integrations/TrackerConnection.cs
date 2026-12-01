using Planner.Domain.Common;

namespace Planner.Domain.Integrations;

/// <summary>A user's connection to a tracker. Credentials arrive already protected: the domain never sees secrets.</summary>
public sealed class TrackerConnection : AggregateRoot
{
    public const int MaxDisplayNameLength = 100;

    private TrackerConnection()
    {
    }

    private TrackerConnection(
        Guid id,
        Guid ownerUserId,
        TrackerType type,
        string displayName,
        string baseUrl,
        AuthMode authMode,
        string encryptedCredentials,
        string? externalTenantId,
        DateTimeOffset now) : base(id)
    {
        OwnerUserId = ownerUserId;
        Type = type;
        DisplayName = displayName;
        BaseUrl = baseUrl;
        AuthMode = authMode;
        EncryptedCredentials = encryptedCredentials;
        ExternalTenantId = externalTenantId;
        Status = ConnectionStatus.Active;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid OwnerUserId { get; private set; }

    public TrackerType Type { get; private set; }

    public string DisplayName { get; private set; } = string.Empty;

    public string BaseUrl { get; private set; } = string.Empty;

    public AuthMode AuthMode { get; private set; }

    /// <summary>Protected payload (see <c>ISecretProtector</c>); opaque to the domain.</summary>
    public string EncryptedCredentials { get; private set; } = string.Empty;

    public string? ExternalTenantId { get; private set; }

    public ConnectionStatus Status { get; private set; }

    public DateTimeOffset? LastCheckedAt { get; private set; }

    /// <summary>
    /// Whether Planner may create issues in the tracker with these credentials (plan 15). Off until the owner switches it on: the issue is
    /// made in the owner's name, whoever of the project asked for it.
    /// </summary>
    public bool AllowIssueCreation { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// When the owner last replaced the credentials; null while they are the ones the connection was made with. The scheduled imports
    /// that stopped because the tracker rejected the old ones start again after it (plan 18).
    /// </summary>
    public DateTimeOffset? CredentialsUpdatedAt { get; private set; }

    public static TrackerConnection Create(
        Guid ownerUserId,
        TrackerType type,
        string displayName,
        string baseUrl,
        AuthMode authMode,
        string encryptedCredentials,
        string? externalTenantId,
        DateTimeOffset now)
    {
        Guard.NotEmpty(ownerUserId);
        Guard.NotEmpty(displayName);
        Guard.Against(displayName.Trim().Length > MaxDisplayNameLength, $"'{nameof(displayName)}' must be at most {MaxDisplayNameLength} characters.");
        Guard.NotEmpty(encryptedCredentials);

        return new TrackerConnection(
            Ids.New(),
            ownerUserId,
            type,
            displayName.Trim(),
            NormalizeBaseUrl(baseUrl),
            authMode,
            encryptedCredentials,
            externalTenantId,
            now);
    }

    /// <summary>Replaces the protected credentials; the connection becomes <see cref="ConnectionStatus.Active"/> again.</summary>
    public void ReplaceCredentials(string encryptedCredentials, DateTimeOffset now)
    {
        Guard.NotEmpty(encryptedCredentials);
        EncryptedCredentials = encryptedCredentials;
        Status = ConnectionStatus.Active;
        CredentialsUpdatedAt = now.ToUniversalTime();
        UpdatedAt = now;
    }

    /// <summary>Switches the creation of issues on or off. False when it already was so (nothing changes then).</summary>
    public bool SetIssueCreation(bool allowed, DateTimeOffset now)
    {
        if (AllowIssueCreation == allowed)
        {
            return false;
        }

        AllowIssueCreation = allowed;
        UpdatedAt = now;
        return true;
    }

    public void MarkChecked(DateTimeOffset now)
    {
        LastCheckedAt = now;
        UpdatedAt = now;
    }

    public void MarkInvalid(DateTimeOffset now)
    {
        Status = ConnectionStatus.Invalid;
        UpdatedAt = now;
    }

    /// <summary>A check succeeded: an invalid connection works again. A revoked one stays revoked.</summary>
    public void MarkActive(DateTimeOffset now)
    {
        if (Status == ConnectionStatus.Invalid)
        {
            Status = ConnectionStatus.Active;
            UpdatedAt = now;
        }
    }

    public void Revoke(DateTimeOffset now)
    {
        Status = ConnectionStatus.Revoked;
        UpdatedAt = now;
    }

    /// <summary>
    /// Absolute http(s) URI, lower-case scheme and host, default port dropped, no trailing slash;
    /// user info, query and fragment are discarded. Whether only https and which hosts are acceptable is a use-case rule.
    /// </summary>
    public static string NormalizeBaseUrl(string baseUrl)
    {
        Guard.NotEmpty(baseUrl);
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new DomainException($"'{nameof(baseUrl)}' must be an absolute http or https URL.");
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        return $"{uri.Scheme}://{uri.Authority}{path}";
    }
}
