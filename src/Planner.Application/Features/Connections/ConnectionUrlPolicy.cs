using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Common;
using Planner.Domain.Integrations;

namespace Planner.Application.Features.Connections;

/// <summary>
/// Decides which addresses the server may call with a user's stored credentials (protection against SSRF):
/// an absolute http(s) URL without user info, query and fragment; for Jira https only and only a host with an allowed suffix;
/// the demo tracker only while it is enabled; Azure DevOps is not available yet.
/// </summary>
public sealed class ConnectionUrlPolicy
{
    public const string BaseUrlField = "baseUrl";
    public const string TrackerTypeField = "trackerType";

    private readonly IOptions<TrackersOptions> _options;

    public ConnectionUrlPolicy(IOptions<TrackersOptions> options)
    {
        _options = options;
    }

    /// <summary>Violations of the combination of tracker type and address; empty when the address is acceptable.</summary>
    public IReadOnlyList<Violation> Check(TrackerType type, string? baseUrl)
    {
        var settings = _options.Value;
        var found = new List<Violation>();

        if (type == TrackerType.AzureDevOps || (type == TrackerType.Fake && !settings.EnableFake))
        {
            found.Add(new Violation(TrackerTypeField, "not_available"));
        }

        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.UserInfo.Length > 0
            || uri.Query.Length > 1
            || uri.Fragment.Length > 1)
        {
            found.Add(new Violation(BaseUrlField, "invalid_format"));
            return found;
        }

        if (type == TrackerType.Jira)
        {
            if (uri.Scheme != Uri.UriSchemeHttps)
            {
                found.Add(new Violation(BaseUrlField, "must_be_https"));
            }
            else if (!IsAllowedHost(uri.Host, settings.Jira.AllowedHostSuffixes))
            {
                found.Add(new Violation(BaseUrlField, "host_not_allowed"));
            }
        }

        return found;
    }

    // A host must be longer than the suffix: "atlassian.net" itself is not "<tenant>.atlassian.net".
    private static bool IsAllowedHost(string host, string[] configured)
    {
        var suffixes = configured.Length > 0 ? configured : [HostRestrictionOptions.DefaultSuffix];
        return suffixes.Any(suffix =>
            !string.IsNullOrWhiteSpace(suffix)
            && host.Length > suffix.Length
            && host.EndsWith(suffix.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
