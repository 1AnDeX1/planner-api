using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;

namespace Planner.Infrastructure.Trackers.Fake;

/// <summary>The failure scenarios of the demo tracker, chosen by the host of the connection's address (docs/trackers.md).</summary>
internal static class FakeScenarios
{
    /// <summary>The failure every call to this address gives, or null when the address works.</summary>
    public static Error? Failure(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return TrackerErrors.BadResponse();
        }

        return uri.Host.ToLowerInvariant() switch
        {
            FakeTrackerAdapter.RejectedHost => TrackerErrors.CredentialsRejected(),
            FakeTrackerAdapter.ForbiddenHost => TrackerErrors.PermissionDenied(),
            FakeTrackerAdapter.DownHost => TrackerErrors.Unavailable(),
            FakeTrackerAdapter.RateLimitedHost => TrackerErrors.RateLimited(),
            _ => null,
        };
    }
}
