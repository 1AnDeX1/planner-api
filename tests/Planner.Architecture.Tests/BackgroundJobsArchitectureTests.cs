using NetArchTest.Rules;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>Background jobs (plan 06): Hangfire is an infrastructure detail, the use cases only know the <c>IJobScheduler</c> port.</summary>
public class BackgroundJobsArchitectureTests
{
    [Fact]
    public void Hangfire_IsUsedOnlyByInfrastructure()
    {
        foreach (var assembly in new[] { Assemblies.Domain, Assemblies.Application, Assemblies.WebApi, Assemblies.TrackersFake, Assemblies.TrackersJira })
        {
            var result = Types.InAssembly(assembly).ShouldNot().HaveDependencyOn("Hangfire").GetResult();

            result.ShouldPass(assembly.GetName().Name);
        }
    }

    [Fact]
    public void HangfireJobs_LiveInInfrastructureBackgroundJobs()
    {
        var result = Types.InAssembly(Assemblies.Infrastructure)
            .That().HaveDependencyOn("Hangfire")
            .Should().ResideInNamespaceStartingWith("Planner.Infrastructure.BackgroundJobs")
            .GetResult();

        result.ShouldPass();
    }
}
