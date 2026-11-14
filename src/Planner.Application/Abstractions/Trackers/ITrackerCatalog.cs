using Planner.Domain.Integrations;

namespace Planner.Application.Abstractions.Trackers;

public sealed record TrackerDescriptor(TrackerType Type, bool Available);

/// <summary>Which trackers the deployment can talk to. Plan 03 replaces the implementation with one that asks the registered adapters.</summary>
public interface ITrackerCatalog
{
    IReadOnlyList<TrackerDescriptor> List();
}
