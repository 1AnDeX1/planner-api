using System.Xml.Linq;
using Planner.Architecture.Tests.Support;

namespace Planner.Architecture.Tests;

/// <summary>
/// The image restores before it copies the sources, so docker/Dockerfile must COPY the project file of every project in the
/// ProjectReference graph of the web API. A project added later and forgotten there fails the image build (NETSDK1004), not the tests.
/// </summary>
public class DockerfileTests
{
    [Fact]
    public void EveryProjectReachableFromWebApi_HasACopyLineInTheDockerfile()
    {
        var copied = CopiedProjectFiles();
        var required = ProjectsReachableFrom(Path.Combine("src", "Planner.WebApi", "Planner.WebApi.csproj"));

        required.ShouldContain("src/Planner.WebApi/Planner.WebApi.csproj");
        required.Except(copied).ShouldBeEmpty("docker/Dockerfile has no COPY line for these projects of the web API graph");
    }

    /// <summary>Repository-relative paths (forward slashes) of the project and everything it references, directly or not.</summary>
    private static HashSet<string> ProjectsReachableFrom(string startRelativePath)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(Path.Combine(Repository.Root, startRelativePath)));

        while (pending.Count > 0)
        {
            var project = pending.Pop();
            if (!found.Add(ToRelative(project)))
            {
                continue;
            }

            foreach (var reference in XDocument.Load(project).Descendants("ProjectReference"))
            {
                var include = ((string?)reference.Attribute("Include") ?? string.Empty).Replace('\\', Path.DirectorySeparatorChar);
                pending.Push(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, include)));
            }
        }

        return found;
    }

    /// <summary>The <c>.csproj</c> sources of the <c>COPY</c> instructions of the Dockerfile.</summary>
    private static HashSet<string> CopiedProjectFiles()
    {
        var dockerfile = Path.Combine(Repository.Root, "docker", "Dockerfile");

        return File.ReadAllLines(dockerfile)
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("COPY ", StringComparison.OrdinalIgnoreCase))
            .SelectMany(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1))
            .Where(token => token.EndsWith(".csproj", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string ToRelative(string fullPath)
        => Path.GetRelativePath(Repository.Root, fullPath).Replace(Path.DirectorySeparatorChar, '/');
}
