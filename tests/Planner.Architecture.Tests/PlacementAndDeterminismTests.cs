using NetArchTest.Rules;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>Where types may live (check 5) and what Domain may call (check 6).</summary>
public class PlacementAndDeterminismTests
{
    [Fact]
    public void Controllers_LiveOnlyInWebApiControllersNamespace()
    {
        var result = Types.InAssemblies(Assemblies.All)
            .That()
            .HaveNameEndingWith("Controller")
            .Should()
            .ResideInNamespaceStartingWith("Planner.WebApi.Controllers")
            .GetResult();

        result.ShouldPass();
    }

    [Fact]
    public void EntityTypeConfigurations_LiveOnlyInInfrastructurePersistenceConfigurations()
    {
        // Matched by name: the test project deliberately does not reference EF Core.
        const string configurationInterface = "Microsoft.EntityFrameworkCore.IEntityTypeConfiguration`1";

        var misplaced = Assemblies.All
            .SelectMany(a => a.GetTypes())
            .Where(t => t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition().FullName == configurationInterface))
            .Where(t => t.Namespace?.StartsWith("Planner.Infrastructure.Persistence.Configurations", StringComparison.Ordinal) != true)
            .Select(t => t.FullName)
            .ToArray();

        misplaced.ShouldBeEmpty();
    }

    [Fact]
    public void Domain_DoesNotUseWallClockUnseededRandomOrRandomGuids()
    {
        ForbiddenCallScanner.Find(Assemblies.Domain).ShouldBeEmpty();
    }

    [Fact]
    public void ForbiddenCallScanner_DetectsViolations()
    {
        // Guards the guard: the scanner must flag these deliberately bad samples.
        var found = ForbiddenCallScanner.Find(typeof(BadSamples).Assembly);

        found.ShouldContain(f => f.Contains("UsesUtcNow") && f.Contains("System.DateTime.get_UtcNow"));
        found.ShouldContain(f => f.Contains("UsesNewGuid") && f.Contains("System.Guid.NewGuid"));
        found.ShouldContain(f => f.Contains("UsesUnseededRandom") && f.Contains("System.Random..ctor"));
        found.ShouldNotContain(f => f.Contains("UsesSeededRandom"));
    }

    private static class BadSamples
    {
        public static DateTime UsesUtcNow() => DateTime.UtcNow;

        public static Guid UsesNewGuid() => Guid.NewGuid();

        public static Random UsesUnseededRandom() => new();

        public static Random UsesSeededRandom() => new(42);
    }
}
