namespace Planner.Application.Abstractions.Trackers;

/// <summary>Configuration section <c>Trackers</c>.</summary>
public sealed class TrackersOptions
{
    public const string SectionName = "Trackers";

    /// <summary>The demo adapter: on in Development and the demo compose, off in production.</summary>
    public bool EnableFake { get; set; }

    public HostRestrictionOptions Jira { get; set; } = new();
}

/// <summary>Which hosts the server may call with a user's credentials (protection against SSRF).</summary>
public sealed class HostRestrictionOptions
{
    public const string DefaultSuffix = ".atlassian.net";

    /// <summary>
    /// Allowed host name suffixes, for example <c>.atlassian.net</c> (the default when nothing is configured).
    /// Empty by default on purpose: the configuration binder appends to a pre-filled array instead of replacing it.
    /// </summary>
    public string[] AllowedHostSuffixes { get; set; } = [];
}
