using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>Check 7: the .csproj files themselves enforce the dependency rule.</summary>
public class ProjectFileTests
{
    [Fact]
    public void Domain_HasNoProjectOrPackageReferences()
    {
        var project = Repository.Project("Planner.Domain");

        Repository.ProjectReferences(project).ShouldBeEmpty();
        Repository.PackageReferences(project).ShouldBeEmpty();
    }

    [Fact]
    public void Application_ReferencesOnlyDomain()
        => Repository.ProjectReferences(Repository.Project("Planner.Application")).ShouldBe(["Planner.Domain"]);

    [Fact]
    public void Infrastructure_ReferencesOnlyApplicationAndDomain()
        => Repository.ProjectReferences(Repository.Project("Planner.Infrastructure"))
            .Order().ShouldBe(["Planner.Application", "Planner.Domain"]);

    [Fact]
    public void TrackerAdapters_ReferenceOnlyApplicationAndDomain()
    {
        var adapters = Repository.SourceProjects()
            .Where(p => Path.GetFileNameWithoutExtension(p).StartsWith("Planner.Infrastructure.Trackers.", StringComparison.Ordinal))
            .ToArray();

        adapters.ShouldNotBeEmpty();
        foreach (var adapter in adapters)
        {
            string.Join(",", Repository.ProjectReferences(adapter).Order()).ShouldBe("Planner.Application,Planner.Domain", adapter);
        }
    }

    [Fact]
    public void WebApi_ReferencesApplicationAndInfrastructureOnly()
    {
        var references = Repository.ProjectReferences(Repository.Project("Planner.WebApi"));

        references.ShouldContain("Planner.Application");
        references.ShouldAllBe(r => r == "Planner.Application" || r.StartsWith("Planner.Infrastructure", StringComparison.Ordinal));
    }

    [Fact]
    public void NoProject_UsesForbiddenPackages()
    {
        var forbidden = new[] { "MediatR", "AutoMapper", "FluentAssertions" };
        var projects = Directory.GetFiles(Repository.Root, "*.csproj", SearchOption.AllDirectories);

        foreach (var project in projects)
        {
            Repository.PackageReferences(project)
                .Where(p => forbidden.Any(f => p.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
                .ShouldBeEmpty(project);
        }
    }
}
