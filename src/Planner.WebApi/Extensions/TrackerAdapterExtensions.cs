using Planner.Application.Abstractions.Trackers;
using Planner.Infrastructure.Trackers.Fake;
using Planner.Infrastructure.Trackers.Jira;

namespace Planner.WebApi.Extensions;

/// <summary>Composition root for the tracker adapters. A new tracker is registered here and nowhere else (docs/trackers.md).</summary>
public static class TrackerAdapterExtensions
{
    /// <summary>
    /// The Jira adapter is always registered (that is what makes <c>jira</c> available in <c>/meta</c>); the demo adapter only while
    /// <c>Trackers:EnableFake</c> is true.
    /// </summary>
    public static IServiceCollection AddTrackerAdapters(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(TrackersOptions.SectionName).Get<TrackersOptions>() ?? new TrackersOptions();

        services.AddJiraTracker();

        if (options.EnableFake)
        {
            services.AddFakeTracker();
        }

        return services;
    }
}
