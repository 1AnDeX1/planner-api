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

    [Fact]
    public void IssueRawHistorySerialization_LivesInApplication_NotInDomain()
    {
        Assemblies.Application.GetType("Planner.Application.Features.Issues.RawHistorySerializer").ShouldNotBeNull();
        Assemblies.Domain.GetTypes().ShouldNotContain(type => type.Name == "RawHistorySerializer");
    }
}
