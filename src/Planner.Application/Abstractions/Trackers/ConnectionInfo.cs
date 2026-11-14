using Planner.Domain.Integrations;

namespace Planner.Application.Abstractions.Trackers;

/// <summary>
/// Everything an adapter needs to talk to a tracker. Exists in decrypted form only for the duration of one call.
/// <c>ToString()</c> never prints secrets (the credentials hide them).
/// </summary>
public sealed record ConnectionInfo(TrackerType Type, string BaseUrl, string? ExternalTenantId, TrackerCredentials Credentials);

public abstract record TrackerCredentials;

/// <summary>Basic authentication with an account email and an API token (Jira Cloud).</summary>
public sealed record ApiTokenCredentials(string Email, string Token) : TrackerCredentials
{
    // Neither the token nor the email (personal data) is ever printed.
    public override string ToString() => $"{nameof(ApiTokenCredentials)} {{ Email = ***, Token = *** }}";
}

/// <summary>For trackers that need no credentials (the demo tracker).</summary>
public sealed record NoCredentials : TrackerCredentials;
