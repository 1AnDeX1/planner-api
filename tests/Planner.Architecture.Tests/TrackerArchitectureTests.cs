using System.Reflection;
using NetArchTest.Rules;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>
/// Independence from the tracker (CLAUDE.md rule 5) and read-only access (rule 6): everything specific to one tracker lives in
/// <c>Planner.Infrastructure.Trackers.*</c>, and the reading port has no way to write. Writing (plan 15, ADR 0016) is a port of its own.
/// </summary>
public class TrackerArchitectureTests
{
    private const string TrackerAssemblyPrefix = "Planner.Infrastructure.Trackers.";

    private static readonly string[] WritingVerbs = ["Create", "Update", "Delete", "Add", "Set", "Post", "Put", "Remove", "Transition"];

    [Fact]
    public void FakeTracker_ReferencesOnlyApplicationAndDomain()
    {
        var referenced = Assemblies.TrackersFake.GetReferencedAssemblies()
            .Select(assembly => assembly.Name!)
            .Where(name => name.StartsWith("Planner.", StringComparison.Ordinal))
            .Order()
            .ToArray();

        referenced.ShouldBe(["Planner.Application", "Planner.Domain"]);
    }

    [Fact]
    public void FakeTracker_DoesNotDependOnInfrastructureWebApiOrOtherTrackers()
    {
        // "Planner.Infrastructure.Persistence" etc. stand for the core Infrastructure assembly, whose namespaces all start with
        // "Planner.Infrastructure." but are not under "Planner.Infrastructure.Trackers.Fake".
        string[] forbidden =
        [
            "Planner.WebApi",
            "Planner.Infrastructure.Persistence",
            "Planner.Infrastructure.Identity",
            "Planner.Infrastructure.Security",
            "Planner.Infrastructure.BackgroundJobs",
            "Planner.Infrastructure.Forecasting",
            "Planner.Infrastructure.Trackers.Jira",
        ];

        var result = Types.InAssembly(Assemblies.TrackersFake).ShouldNot().HaveDependencyOnAny(forbidden).GetResult();

        result.ShouldPass();
    }

    [Fact]
    public void FakeTracker_DoesNotUseSystemRandomRandomGuidsOrTheWallClock()
    {
        // The demo data must be the same on every machine (plan 05): only the own PCG32 generator may produce numbers.
        Types.InAssembly(Assemblies.TrackersFake).ShouldNot().HaveDependencyOn("System.Random").GetResult().ShouldPass();
        ForbiddenCallScanner.Find(Assemblies.TrackersFake).ShouldBeEmpty();
    }

    // ---- The Jira adapter (plan 08)

    [Fact]
    public void JiraTracker_ReferencesOnlyApplicationAndDomain_OfTheProjectsOfPlanner()
    {
        var referenced = Assemblies.TrackersJira.GetReferencedAssemblies()
            .Select(assembly => assembly.Name!)
            .Where(name => name.StartsWith("Planner.", StringComparison.Ordinal))
            .Order()
            .ToArray();

        referenced.ShouldBe(["Planner.Application", "Planner.Domain"]);
    }

    [Fact]
    public void JiraTracker_DoesNotDependOnInfrastructureWebApiOrTheDemoTracker()
    {
        string[] forbidden =
        [
            "Planner.WebApi",
            "Planner.Infrastructure.Persistence",
            "Planner.Infrastructure.Identity",
            "Planner.Infrastructure.Security",
            "Planner.Infrastructure.BackgroundJobs",
            "Planner.Infrastructure.Forecasting",
            "Planner.Infrastructure.Trackers.Fake",
        ];

        Types.InAssembly(Assemblies.TrackersJira).ShouldNot().HaveDependencyOnAny(forbidden).GetResult().ShouldPass();
        Types.InAssembly(Assemblies.TrackersFake).ShouldNot().HaveDependencyOn("Planner.Infrastructure.Trackers.Jira").GetResult().ShouldPass();
    }

    [Fact]
    public void JiraTracker_TakesTimeFromTimeProvider_NotFromTheWallClock()
        => ForbiddenCallScanner.Find(Assemblies.TrackersJira).ShouldBeEmpty();

    [Fact]
    public void Domain_Application_AndWebApi_DoNotReferenceTheJiraAdapter_ExceptTheCompositionRoot()
    {
        foreach (var assembly in new[] { Assemblies.Domain, Assemblies.Application })
        {
            assembly.GetReferencedAssemblies().Select(reference => reference.Name).ShouldNotContain("Planner.Infrastructure.Trackers.Jira", assembly.GetName().Name);
        }

        // WebApi sees the adapter only in Extensions (the composition root), never in controllers, contracts, middleware or the rest.
        var outsideTheRoot = Types.InAssembly(Assemblies.WebApi)
            .That().DoNotResideInNamespaceStartingWith("Planner.WebApi.Extensions")
            .ShouldNot().HaveDependencyOn("Planner.Infrastructure.Trackers.Jira")
            .GetResult();

        outsideTheRoot.ShouldPass();
    }

    [Fact]
    public void Domain_Application_AndWebApi_KnowNothingOfJiraSpecifics_NoCustomFieldIds_AndAtlassianOnlyAsAHostName()
    {
        // Source text of the three projects (no tests): "customfield_" never; "atlassian" only inside a host name such as ".atlassian.net"
        // (the default of the allowed hosts and the examples of the API), never as logic.
        foreach (var project in new[] { "Planner.Domain", "Planner.Application", "Planner.WebApi" })
        {
            var directory = Path.Combine(Repository.Root, "src", project);
            var sources = Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories)
                .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                               && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

            foreach (var path in sources)
            {
                var text = File.ReadAllText(path);
                text.ShouldNotContain("customfield_", Case.Insensitive, path);

                var withoutHostNames = System.Text.RegularExpressions.Regex.Replace(text, @"[\w.-]*atlassian\.net", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                withoutHostNames.ShouldNotContain("atlassian", Case.Insensitive, path);
            }
        }
    }

    [Fact]
    public void Controllers_DoNotUseTrackerAdapterTypes()
    {
        var result = Types.InAssembly(Assemblies.WebApi)
            .That()
            .ResideInNamespaceStartingWith("Planner.WebApi.Controllers")
            .ShouldNot()
            .HaveDependencyOnAny("Planner.Infrastructure.Trackers", "Planner.Application.Abstractions.Trackers")
            .GetResult();

        result.ShouldPass();
    }

    [Fact]
    public void TrackerAdapters_AreImplementedOnlyInTrackerAssemblies()
    {
        var port = typeof(Planner.Application.Abstractions.Trackers.ITrackerAdapter);

        var misplaced = Assemblies.All
            .Where(assembly => !assembly.GetName().Name!.StartsWith(TrackerAssemblyPrefix, StringComparison.Ordinal))
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && port.IsAssignableFrom(type))
            .Select(type => type.FullName)
            .ToArray();

        misplaced.ShouldBeEmpty();
    }

    [Fact]
    public void Domain_Application_AndWebApi_DoNotDefineTypesNamedAfterATracker()
    {
        string[] trackerNames = ["Jira", "Atlassian", "AzureDevOps"];

        var offenders = new[] { Assemblies.Domain, Assemblies.Application, Assemblies.WebApi }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => trackerNames.Any(name => type.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
            .Select(type => type.FullName)
            .ToArray();

        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void TrackerPort_HasNoWriteOperations()
    {
        var writing = typeof(Planner.Application.Abstractions.Trackers.ITrackerAdapter)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Select(method => method.Name)
            .Where(name => WritingVerbs.Any(verb => name.StartsWith(verb, StringComparison.Ordinal)))
            .ToArray();

        writing.ShouldBeEmpty();
    }

    [Fact]
    public void TrackerPorts_ReadingAndWriting_AreSeparate_AndNoClassIsBoth()
    {
        var reader = typeof(Planner.Application.Abstractions.Trackers.ITrackerAdapter);
        var writer = typeof(Planner.Application.Abstractions.Trackers.ITrackerIssueCreator);

        reader.GetInterfaces().ShouldNotContain(writer);
        writer.GetInterfaces().ShouldNotContain(reader);
        Assemblies.All
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsClass && reader.IsAssignableFrom(type) && writer.IsAssignableFrom(type))
            .ShouldBeEmpty();
    }

    [Fact]
    public void TrackerIssueCreator_OnlyCreates_AndIsImplementedOnlyInTrackerAssemblies()
    {
        var writer = typeof(Planner.Application.Abstractions.Trackers.ITrackerIssueCreator);

        // One way to write and no other: nothing updates, deletes or moves anything in a tracker.
        writer.GetMethods().Where(method => !method.IsSpecialName).Select(method => method.Name).ShouldBe(["CreateIssueAsync"]);
        Assemblies.All
            .Where(assembly => !assembly.GetName().Name!.StartsWith(TrackerAssemblyPrefix, StringComparison.Ordinal))
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && writer.IsAssignableFrom(type))
            .ShouldBeEmpty();
    }

    [Fact]
    public void TrackerIssueCreator_IsUsedOnlyByTheCreationOfAnIssueFromAForecast()
    {
        // The import, the linking and every other use case see the reading port only.
        var users = Assemblies.Application.GetTypes()
            .Where(type => type.GetConstructors().Any(constructor => constructor.GetParameters().Any(parameter =>
                parameter.ParameterType == typeof(Planner.Application.Abstractions.Trackers.ITrackerIssueCreatorFactory)
                || parameter.ParameterType == typeof(Planner.Application.Abstractions.Trackers.ITrackerIssueCreator))))
            .Select(type => type.Name)
            .ToArray();

        users.ShouldBe(["CreateTrackerIssueHandler"]);
    }

    [Fact]
    public void TrackerCapabilities_DoNotClaimMoreThanThePortOffers()
    {
        // A capability may be claimed only when the port has the matching method: the backlog and its active sprint (plan 17) are
        // SearchOpenIssuesAsync; there is no method for links of issues.
        var methods = typeof(Planner.Application.Abstractions.Trackers.ITrackerAdapter).GetMethods().Select(method => method.Name).ToArray();

        methods.ShouldContain("SearchOpenIssuesAsync");
        methods.ShouldNotContain(name => name.Contains("Link", StringComparison.Ordinal));
        new Planner.Infrastructure.Trackers.Fake.FakeTrackerAdapter().Capabilities.ShouldSatisfyAllConditions(
            capabilities => capabilities.SupportsBacklog.ShouldBeTrue(),
            capabilities => capabilities.SupportsSprints.ShouldBeTrue(),
            capabilities => capabilities.SupportsLinks.ShouldBeFalse());
    }
}
