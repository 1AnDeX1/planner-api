using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;

namespace Planner.Infrastructure.Trackers;

/// <summary>Collects every registered <see cref="ITrackerIssueCreator"/>; there is at most one per tracker type.</summary>
public sealed class TrackerIssueCreatorFactory : ITrackerIssueCreatorFactory
{
    private readonly Dictionary<TrackerType, ITrackerIssueCreator> _creators;

    public TrackerIssueCreatorFactory(IEnumerable<ITrackerIssueCreator> creators)
    {
        ArgumentNullException.ThrowIfNull(creators);

        _creators = [];
        foreach (var creator in creators)
        {
            if (!_creators.TryAdd(creator.Type, creator))
            {
                throw new InvalidOperationException($"More than one issue creator is registered for {creator.Type}.");
            }
        }
    }

    public ITrackerIssueCreator? Get(TrackerType type) => _creators.GetValueOrDefault(type);
}
