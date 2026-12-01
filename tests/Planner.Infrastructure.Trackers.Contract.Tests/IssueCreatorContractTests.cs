using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Trackers;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Fake;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Jira;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Contract.Tests;

/// <summary>The project of the demo dataset both subclasses create issues in.</summary>
internal static class CreationProject
{
    public static FakeProjectData Demo => StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "DEMO");

    // Every issue of the data, the ones that exist only on the backlog included (plan 17).
    public static int HighestKeyNumber => Demo.AllIssues.Max(issue => int.Parse(issue.Key[(issue.Key.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture));

    public static string IssueType => Demo.Issues[0].IssueType;

    public static string Component => Demo.Issues.SelectMany(issue => issue.Components).First();
}

public class FakeIssueCreatorContractTests : TrackerIssueCreatorContractTests
{
    private static ConnectionInfo On(string host) => new(TrackerType.Fake, $"https://{host}", null, new NoCredentials());

    protected override ITrackerIssueCreator CreateCreator() => new FakeTrackerIssueCreator();

    protected override ITrackerAdapter CreateAdapter() => new FakeTrackerAdapter();

    protected override ConnectionInfo ValidConnection => On("demo.fake.local");

    protected override IReadOnlyList<(ConnectionInfo Connection, string ExpectedCode)> FailureScenarios =>
    [
        (On("rejected.fake.local"), TrackerErrors.CredentialsRejectedCode),
        (On("forbidden.fake.local"), TrackerErrors.PermissionDeniedCode),
        (On("down.fake.local"), TrackerErrors.RequestNotSentCode),
        (On("ratelimited.fake.local"), TrackerErrors.RateLimitedCode),
    ];

    protected override string KnownProjectKey => "DEMO";

    protected override int HighestKeyNumber => CreationProject.HighestKeyNumber;

    protected override string KnownIssueType => CreationProject.IssueType;

    protected override string KnownComponent => CreationProject.Component;

    protected override Uri? ExpectedUrl(string key) => null;

    // ---- Specific to the demo tracker

    [Fact]
    public async Task Create_NumbersGrowFromTheHighestKeyOfTheData_AndNothingIsAddedToIt()
    {
        var creator = new FakeTrackerIssueCreator();
        var request = new CreateIssueRequest("DEMO", "One more", null, KnownIssueType, [], [], null);

        var first = await creator.CreateIssueAsync(ValidConnection, request, TestContext.Current.CancellationToken);
        var second = await creator.CreateIssueAsync(ValidConnection, request, TestContext.Current.CancellationToken);
        var read = await new FakeTrackerAdapter().GetIssueByKeyAsync(ValidConnection, "DEMO", first.Value.Key, TestContext.Current.CancellationToken);

        first.Value.Key.ShouldBe($"DEMO-{HighestKeyNumber + 1}");
        second.Value.Key.ShouldBe($"DEMO-{HighestKeyNumber + 2}");
        read.Value.ShouldBeNull();
    }
}

public class JiraIssueCreatorContractTests : TrackerIssueCreatorContractTests
{
    private static readonly Lazy<JiraDatasetServer> Shared = new(() => JiraDatasetServer.Start(), LazyThreadSafetyMode.ExecutionAndPublication);

    private static JiraDatasetServer Server => Shared.Value;

    private static ServiceProvider Container()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddJiraTracker();
        return services.BuildServiceProvider();
    }

    protected override ITrackerIssueCreator CreateCreator() => Container().GetServices<ITrackerIssueCreator>().Single();

    protected override ITrackerAdapter CreateAdapter() => Container().GetServices<ITrackerAdapter>().Single();

    protected override ConnectionInfo ValidConnection => Server.Connection();

    protected override IReadOnlyList<(ConnectionInfo Connection, string ExpectedCode)> FailureScenarios =>
    [
        (Server.Connection(JiraDatasetServer.RejectedEmail), TrackerErrors.CredentialsRejectedCode),
        (Server.Connection(JiraDatasetServer.ForbiddenEmail), TrackerErrors.PermissionDeniedCode),
        (Server.Connection(JiraDatasetServer.DeniedEmail), TrackerErrors.CredentialsRejectedCode),
        (Server.Connection(JiraDatasetServer.DownEmail), TrackerErrors.RequestNotSentCode),
        (Server.Connection(JiraDatasetServer.RateLimitedEmail), TrackerErrors.RateLimitedCode),
    ];

    protected override string KnownProjectKey => "DEMO";

    protected override int HighestKeyNumber => CreationProject.HighestKeyNumber;

    protected override string KnownIssueType => CreationProject.IssueType;

    protected override string KnownComponent => CreationProject.Component;

    protected override Uri? ExpectedUrl(string key) => new($"{Server.Url.TrimEnd('/')}/browse/{key}");
}
