using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>
/// The adapter only reads (CLAUDE.md rule 6): every request it sends over a whole import is a GET or one of the three POSTs that read.
/// The one request of the project that writes belongs to the issue creator (plan 15, ADR 0016), which is not part of the adapter.
/// </summary>
public class ReadOnlyTests
{
    private static readonly string[] ReadingPosts =
    [
        "/rest/api/3/search/jql",
        "/rest/api/3/issue/bulkfetch",
        "/rest/api/3/changelog/bulkfetch",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EveryMethod_OfTheAdapter_SendsOnlyGetRequests_AndTheThreeReadingPosts()
    {
        using var server = JiraDatasetServer.Start();
        using var harness = Harness.Create();
        var adapter = harness.Adapter;
        var connection = server.Connection();
        var small = StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "SMALL");

        await adapter.TestConnectionAsync(connection, Ct);
        await adapter.ListProjectsAsync(connection, Ct);
        var page = await adapter.ListCompletedIssueIdsAsync(connection, "SMALL", DateTimeOffset.UnixEpoch, null, Ct);
        await adapter.GetIssuesWithHistoryAsync(connection, "SMALL", page.Value.Ids, Ct);
        await adapter.GetIssueByKeyAsync(connection, "SMALL", small.Issues[0].Key, Ct);
        await adapter.FindPersonsAsync(connection, "Olena", Ct);
        await adapter.SearchOpenIssuesAsync(connection, "SMALL", new BacklogQuery(BacklogScope.Backlog, "export", 0, 10), Ct);

        var requests = server.Server.LogEntries.Select(entry => (Method: entry.RequestMessage!.Method.ToUpperInvariant(), entry.RequestMessage.Path)).ToList();

        requests.Count.ShouldBeGreaterThan(8);
        requests.ShouldNotContain(request => request.Path.Contains("worklog", StringComparison.OrdinalIgnoreCase), "the records of the worklog (and their authors) are never read");
        requests.Select(request => request.Method).Distinct().Order().ShouldBe(["GET", "POST"]);
        requests.Where(request => request.Method == "POST").Select(request => request.Path).Distinct().Order().ShouldBe(ReadingPosts.Order());
    }

    [Fact]
    public void TheAdapter_HasNoMethodThatWrites()
    {
        string[] writing = ["Create", "Update", "Delete", "Add", "Set", "Post", "Put", "Remove", "Transition", "Assign", "Comment"];

        var methods = typeof(JiraTrackerServiceCollectionExtensions).Assembly.GetTypes()
            .Where(type => type.Namespace?.StartsWith("Planner.Infrastructure.Trackers.Jira", StringComparison.Ordinal) == true && type.Name.StartsWith("JiraTrackerAdapter", StringComparison.Ordinal))
            .SelectMany(type => type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
            .Select(method => method.Name);

        methods.ShouldNotContain(name => writing.Any(verb => name.StartsWith(verb, StringComparison.Ordinal)));
    }

    [Fact]
    public void TheHttpClient_OffersOnlyGetAndPost_AndPostOnlyForTheReadingEndpoints()
    {
        // The reading POSTs are the only ones: a new call site of PostAsync must name one of them (see the registry above).
        var sources = Directory.GetFiles(RepositoryRoot.SourceDirectory("Planner.Infrastructure.Trackers.Jira"), "*.cs", SearchOption.AllDirectories);

        var postCalls = sources
            .SelectMany(path => File.ReadAllLines(path).Where(line => line.Contains("PostAsync<", StringComparison.Ordinal) && !line.Contains("Task<Result<T>> PostAsync", StringComparison.Ordinal)))
            .Count();
        var forbidden = sources.Where(path => File.ReadAllText(path).Contains("HttpMethod.Put", StringComparison.Ordinal)
                                              || File.ReadAllText(path).Contains("HttpMethod.Delete", StringComparison.Ordinal)
                                              || File.ReadAllText(path).Contains("HttpMethod.Patch", StringComparison.Ordinal));

        postCalls.ShouldBe(4, "search of the completed issues, search of the open ones, bulkfetch of issues, bulkfetch of changelogs");
        forbidden.ShouldBeEmpty();
    }

    [Fact]
    public void OnlyTheIssueCreator_SendsARequestThatWrites()
    {
        var sources = Directory.GetFiles(RepositoryRoot.SourceDirectory("Planner.Infrastructure.Trackers.Jira"), "*.cs", SearchOption.AllDirectories);

        var writers = sources
            .Where(path => File.ReadAllText(path).Contains(".PostOnceAsync<", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToArray();

        writers.ShouldBe(["JiraIssueCreator.cs"]);
    }
}

internal static class RepositoryRoot
{
    public static string SourceDirectory(string project)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "planner-api.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("planner-api.sln was not found above the test binaries."), "src", project);
    }
}
