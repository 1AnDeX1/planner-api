namespace Planner.Architecture.Tests.Support;

internal static class ArchResultExtensions
{
    public static void ShouldPass(this NetArchTest.Rules.TestResult result, string? context = null)
        => result.IsSuccessful.ShouldBeTrue(
            $"{context} violating types: {string.Join(", ", result.FailingTypeNames ?? [])}");
}
