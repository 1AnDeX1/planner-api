using System.Net;
using System.Net.Http.Headers;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;

namespace Planner.Infrastructure.Trackers.Jira.Http;

/// <summary>The agreed failure codes (plan 03, docs/trackers.md) for what Jira answers. The body of an answer is never part of an error.</summary>
internal static class JiraErrorMapper
{
    /// <summary>
    /// 401 is rejected credentials. 403 is a missing permission, except that Jira answers 403 with <c>X-Seraph-LoginReason: AUTHENTICATION_DENIED</c>
    /// after a series of failed logins, which is rejected credentials too (<b>verify</b>). 404 is not found, 429 (after the retries) is rate limited,
    /// 5xx and 408 are unavailable; any other status (a 400 for a request the adapter should not have sent) is a bad response.
    /// </summary>
    public static Error Map(HttpStatusCode status, HttpResponseHeaders headers)
    {
        ArgumentNullException.ThrowIfNull(headers);

        return (int)status switch
        {
            401 => TrackerErrors.CredentialsRejected(),
            403 => IsAuthenticationDenied(headers) ? TrackerErrors.CredentialsRejected() : TrackerErrors.PermissionDenied(),
            404 => TrackerErrors.NotFound(),
            429 => TrackerErrors.RateLimited(),
            408 or >= 500 => TrackerErrors.Unavailable(),
            _ => TrackerErrors.BadResponse(),
        };
    }

    private static bool IsAuthenticationDenied(HttpResponseHeaders headers)
        => headers.TryGetValues("X-Seraph-LoginReason", out var values)
           && values.Any(value => value.Contains("AUTHENTICATION_DENIED", StringComparison.OrdinalIgnoreCase));
}
