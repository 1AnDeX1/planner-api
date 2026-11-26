using NetArchTest.Rules;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>Plan 04: text processing and issue logic stay pure (no HTTP, no EF, no framework extensions, no wall clock, no random ids).</summary>
public class DataPreparationArchitectureTests
{
    private static readonly string[] PureNamespaces = ["Planner.Domain.Text", "Planner.Domain.Issues"];

    private static readonly string[] ForbiddenDependencies =
    [
        "System.Net.Http",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Extensions",
        "Microsoft.AspNetCore",
        "Hangfire",
        "Planner.Application",
        "Planner.Infrastructure",
        "Planner.WebApi",
    ];

    [Theory]
    [InlineData("Planner.Domain.Text")]
    [InlineData("Planner.Domain.Issues")]
    public void PureNamespace_DoesNotDependOnHttpEfOrFrameworkExtensions(string @namespace)
    {
        var types = Types.InAssembly(Assemblies.Domain).That().ResideInNamespaceStartingWith(@namespace);

        types.GetTypes().ShouldNotBeEmpty($"{@namespace} must contain types");
        types.ShouldNot().HaveDependencyOnAny(ForbiddenDependencies).GetResult().ShouldPass(@namespace);
    }

    [Fact]
    public void PureNamespaces_DoNotCallTheWallClockUnseededRandomOrRandomGuids()
    {
        var offenders = ForbiddenCallScanner.Find(Assemblies.Domain)
            .Where(call => PureNamespaces.Any(ns => call.StartsWith(ns + ".", StringComparison.Ordinal)))
            .ToArray();

        offenders.ShouldBeEmpty();
    }

    [Fact]
    public void StopWords_ArePartOfTheDomainAssembly()
        => Assemblies.Domain.GetType("Planner.Domain.Text.StopWords").ShouldNotBeNull();

    // ---- plan 13 (ADR 0014): the time of an issue is its logged time, else its estimate; nothing else about time is kept ----------------

    [Fact]
    public void TheTimeOfAnIssue_IsOneResolverInTheDomain()
        => Assemblies.Domain.GetType("Planner.Domain.Issues.TargetTimeResolver").ShouldNotBeNull();

    [Theory]
    [InlineData("StatusRole")]
    [InlineData("StatusRoleSuggester")]
    [InlineData("ProjectStatus")]
    [InlineData("StatusInterval")]
    [InlineData("TrackerCategory")]
    [InlineData("WorkCalendar")]
    [InlineData("TimelineBuilder")]
    [InlineData("ActiveTimeCalculator")]
    [InlineData("RawHistorySerializer")]
    [InlineData("IIssueRawHistoryStore")]
    [InlineData("IssueRawHistoryRow")]
    public void StatusesCalendarsTimelinesAndRawHistory_AreGone(string name)
        => Assemblies.All.SelectMany(assembly => assembly.GetTypes()).ShouldNotContain(type => type.Name == name);

    [Fact]
    public void NoTypeKeepsAWorklogOfItsOwn_OnlyTheTotalOfAnIssueIsImported()
    {
        // The logged time is one number of the issue (TimeSpentMinutes) and a value of TargetSource; a worklog entry (who logged what, when) is never a type.
        Assemblies.All.SelectMany(assembly => assembly.GetTypes())
            .ShouldNotContain(type => type.Name.Contains("Worklog", StringComparison.OrdinalIgnoreCase), "there must be no type of a worklog entry");
    }

    [Fact]
    public void TheJiraAdapter_NeverAsksForTheWorklogOrItsAggregates()
    {
        // Privacy (docs/privacy.md): an entry of a worklog names its author. The adapter asks only for the totals of the issue (timespent, timeoriginalestimate).
        var directory = Path.Combine(Repository.Root, "src", "Planner.Infrastructure.Trackers.Jira");
        var sources = Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

        foreach (var path in sources)
        {
            var text = File.ReadAllText(path);
            text.ShouldNotContain("/worklog", Case.Insensitive, path);
            text.ShouldNotContain("aggregatetime", Case.Insensitive, path);
            text.ShouldNotContain("\"worklog\"", Case.Insensitive, path);
            text.ShouldNotContain("\"aggregate", Case.Insensitive, path);
        }
    }
}
