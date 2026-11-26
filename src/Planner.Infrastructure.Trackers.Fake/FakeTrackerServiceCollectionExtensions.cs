using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Planner.Application.Abstractions.Trackers;
using Planner.Infrastructure.Trackers.Fake.Data;

namespace Planner.Infrastructure.Trackers.Fake;

public static class FakeTrackerServiceCollectionExtensions
{
    /// <summary>Registers the demo tracker (reading and the creation of issues). The composition root calls it only when <c>Trackers:EnableFake</c> is true.</summary>
    public static IServiceCollection AddFakeTracker(this IServiceCollection services)
    {
        services.TryAddSingleton<IFakeDataSource>(StandardFakeDataSource.Instance);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITrackerAdapter, FakeTrackerAdapter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ITrackerIssueCreator, FakeTrackerIssueCreator>());
        return services;
    }
}
