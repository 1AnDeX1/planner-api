using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Trackers;

/// <summary>Collects every registered <see cref="ITrackerAdapter"/>; there is at most one per tracker type.</summary>
public sealed class TrackerAdapterFactory : ITrackerAdapterFactory
{
    private readonly Dictionary<TrackerType, ITrackerAdapter> _adapters;

    public TrackerAdapterFactory(IEnumerable<ITrackerAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        _adapters = [];
        foreach (var adapter in adapters)
        {
            if (!_adapters.TryAdd(adapter.Type, adapter))
            {
                throw new InvalidOperationException($"More than one tracker adapter is registered for {adapter.Type}.");
            }
        }
    }

    public bool IsAvailable(TrackerType type) => _adapters.ContainsKey(type);

    public ITrackerAdapter? Get(TrackerType type) => _adapters.GetValueOrDefault(type);
}
