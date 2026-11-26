using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Trackers;

/// <summary>
/// What <c>GET /meta</c> reports: Jira and Azure DevOps are always listed, the demo tracker only while it is enabled;
/// a tracker is available when an adapter for it is registered.
/// </summary>
public sealed class TrackerCatalog : ITrackerCatalog
{
    private readonly IOptions<TrackersOptions> _options;
    private readonly ITrackerAdapterFactory _adapters;

    public TrackerCatalog(IOptions<TrackersOptions> options, ITrackerAdapterFactory adapters)
    {
        _options = options;
        _adapters = adapters;
    }

    public IReadOnlyList<TrackerDescriptor> List()
    {
        List<TrackerDescriptor> trackers =
        [
            new(TrackerType.Jira, _adapters.IsAvailable(TrackerType.Jira)),
            new(TrackerType.AzureDevOps, _adapters.IsAvailable(TrackerType.AzureDevOps)),
        ];

        if (_options.Value.EnableFake)
        {
            trackers.Add(new(TrackerType.Fake, _adapters.IsAvailable(TrackerType.Fake)));
        }

        return trackers;
    }
}
