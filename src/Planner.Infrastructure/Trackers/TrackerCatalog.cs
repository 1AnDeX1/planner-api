using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Trackers;

/// <summary>
/// What <c>GET /meta</c> reports: Jira and Azure DevOps are always listed, the demo tracker only while it is enabled;
/// a tracker is available when an adapter for it is registered.
/// </summary>
public sealed class TrackerCatalog(IOptions<TrackersOptions> options, ITrackerAdapterFactory adapters) : ITrackerCatalog
{
    public IReadOnlyList<TrackerDescriptor> List()
    {
        List<TrackerDescriptor> trackers =
        [
            new(TrackerType.Jira, adapters.IsAvailable(TrackerType.Jira)),
            new(TrackerType.AzureDevOps, adapters.IsAvailable(TrackerType.AzureDevOps)),
        ];

        if (options.Value.EnableFake)
        {
            trackers.Add(new(TrackerType.Fake, adapters.IsAvailable(TrackerType.Fake)));
        }

        return trackers;
    }
}
