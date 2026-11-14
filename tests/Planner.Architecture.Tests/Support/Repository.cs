using System.Xml.Linq;

namespace Planner.Architecture.Tests.Support;

/// <summary>Access to the repository files (project files, sources), found by walking up to <c>planner-api.sln</c>.</summary>
internal static class Repository
{
    public static string Root { get; } = FindRoot();

    public static IEnumerable<string> SourceProjects()
        => Directory.GetFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories);

    public static string Project(string name)
        => Path.Combine(Root, "src", name, name + ".csproj");

    /// <summary>Names (without extension) of the projects referenced via <c>ProjectReference</c>.</summary>
    public static IReadOnlyList<string> ProjectReferences(string csprojPath)
        => XDocument.Load(csprojPath)
            .Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension((string?)e.Attribute("Include") ?? string.Empty))
            .ToArray();

    public static IReadOnlyList<string> PackageReferences(string csprojPath)
        => XDocument.Load(csprojPath)
            .Descendants("PackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .ToArray();

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "planner-api.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
               ?? throw new InvalidOperationException("planner-api.sln was not found above " + AppContext.BaseDirectory);
    }
}
