namespace Planner.WebApi.IntegrationTests.TestSupport;

/// <summary>Files of the repository (documents, the contract snapshot), found by walking up to <c>planner-api.sln</c>.</summary>
internal static class RepositoryPaths
{
    public static string Root { get; } = FindRoot();

    public static string Docs(string name) => Path.Combine(Root, "docs", name);

    /// <summary>The folder of the test project sources (the snapshot is written there when <c>UPDATE_SNAPSHOT=1</c>).</summary>
    public static string TestProject { get; } = Path.Combine(Root, "tests", "Planner.WebApi.IntegrationTests");

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "planner-api.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("planner-api.sln was not found above " + AppContext.BaseDirectory);
    }
}
