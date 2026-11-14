using NetArchTest.Rules;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>Dependency rule of Clean Architecture (plans/00-architecture.md, section 3.5, checks 1-4).</summary>
public class LayerDependencyTests
{
    private static readonly string[] OuterLayers =
        ["Planner.Application", "Planner.Infrastructure", "Planner.WebApi"];

    [Fact]
    public void Domain_DoesNotDependOnOtherLayersOrFrameworks()
    {
        var result = Types.InAssembly(Assemblies.Domain)
            .ShouldNot()
            .HaveDependencyOnAny(
                [
                    .. OuterLayers,
                    "Microsoft.EntityFrameworkCore",
                    "Microsoft.AspNetCore",
                    "Hangfire",
                    "System.Net.Http",
                    "Microsoft.Extensions",
                ])
            .GetResult();

        result.ShouldPass();
    }

    [Fact]
    public void Application_DoesNotDependOnInfrastructureWebApiOrFrameworks()
    {
        var result = Types.InAssembly(Assemblies.Application)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Planner.Infrastructure",
                "Planner.WebApi",
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore",
                "Hangfire")
            .GetResult();

        result.ShouldPass();
    }

    [Fact]
    public void Infrastructure_DoesNotDependOnWebApi()
    {
        foreach (var assembly in Assemblies.Infrastructures)
        {
            var result = Types.InAssembly(assembly)
                .ShouldNot()
                .HaveDependencyOn("Planner.WebApi")
                .GetResult();

            result.ShouldPass(assembly.GetName().Name);
        }
    }

    [Fact]
    public void TrackerAdapters_DoNotDependOnEachOther()
    {
        const string prefix = "Planner.Infrastructure.Trackers.";
        var adapters = Assemblies.Infrastructures
            .Where(a => a.GetName().Name!.StartsWith(prefix, StringComparison.Ordinal))
            .ToArray();

        foreach (var adapter in adapters)
        {
            var others = adapters
                .Where(other => other != adapter)
                .Select(other => other.GetName().Name!)
                .ToArray();
            if (others.Length == 0)
            {
                continue;
            }

            var result = Types.InAssembly(adapter).ShouldNot().HaveDependencyOnAny(others).GetResult();

            result.ShouldPass(adapter.GetName().Name);
        }
    }

    [Fact]
    public void Controllers_DoNotDependOnInfrastructure()
    {
        var result = Types.InAssembly(Assemblies.WebApi)
            .That()
            .ResideInNamespaceStartingWith("Planner.WebApi.Controllers")
            .ShouldNot()
            .HaveDependencyOn("Planner.Infrastructure")
            .GetResult();

        result.ShouldPass();
    }
}
