using System.Reflection;

namespace Planner.Architecture.Tests.Support;

/// <summary>The production assemblies under test. They are loaded by name; the test project references all of them.</summary>
internal static class Assemblies
{
    public static Assembly Domain { get; } = Load("Planner.Domain");

    public static Assembly Application { get; } = Load("Planner.Application");

    public static Assembly Infrastructure { get; } = Load("Planner.Infrastructure");

    public static Assembly TrackersFake { get; } = Load("Planner.Infrastructure.Trackers.Fake");

    public static Assembly TrackersJira { get; } = Load("Planner.Infrastructure.Trackers.Jira");

    public static Assembly WebApi { get; } = Load("Planner.WebApi");

    /// <summary>Every <c>Planner.Infrastructure*</c> assembly (core and tracker adapters).</summary>
    public static IReadOnlyList<Assembly> Infrastructures { get; } = [Infrastructure, TrackersFake, TrackersJira];

    public static IReadOnlyList<Assembly> All { get; } = [Domain, Application, Infrastructure, TrackersFake, TrackersJira, WebApi];

    private static Assembly Load(string name) => Assembly.Load(new AssemblyName(name));
}
