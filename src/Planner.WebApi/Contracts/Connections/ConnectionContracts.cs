using Planner.Domain.Integrations;

namespace Planner.WebApi.Contracts.Connections;

/// <summary>
/// Credentials of a tracker account. Write-only: no response contains them. <c>ToString()</c> hides the values.
/// </summary>
public sealed record CredentialsRequest(string? Email, string? Token)
{
    public override string ToString() => $"{nameof(CredentialsRequest)} {{ Email = ***, Token = *** }}";
}

/// <summary>Body of <c>POST /connections</c>. <c>credentials</c> is required for <c>apiToken</c> and ignored for <c>none</c>.</summary>
public sealed record CreateConnectionRequest(
    TrackerType? TrackerType,
    string? DisplayName,
    string? BaseUrl,
    AuthMode? AuthMode,
    CredentialsRequest? Credentials);

/// <summary>Body of <c>PUT /connections/{id}/settings</c>.</summary>
public sealed record UpdateConnectionSettingsRequest(bool? AllowIssueCreation);

/// <summary>Body of <c>PUT /connections/{id}/credentials</c>.</summary>
public sealed record ReplaceCredentialsRequest(CredentialsRequest? Credentials);
