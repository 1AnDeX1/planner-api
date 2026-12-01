using Microsoft.Extensions.DependencyInjection;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Jira;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Contract.Tests;

/// <summary>
/// The contract tests for the Jira adapter (plan 08, test 14): a WireMock server answers in Jira's format with the issues of the demo
/// tracker, and everything that holds for the demo adapter must hold for Jira too. The inherited tests run unchanged.
/// </summary>
public class JiraAdapterContractTests : TrackerAdapterContractTests
{
    private static readonly Lazy<JiraDatasetServer> Shared = new(() => JiraDatasetServer.Start(), LazyThreadSafetyMode.ExecutionAndPublication);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JiraDatasetServer Server => Shared.Value;

    protected override ITrackerAdapter CreateAdapter()
    {
        // A new container per adapter, so that nothing cached (time zone, Story Points field) leaks from one test into the next.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddJiraTracker();
        return services.BuildServiceProvider().GetServices<ITrackerAdapter>().Single();
    }

    protected override TrackerType ExpectedType => TrackerType.Jira;

    protected override ConnectionInfo ValidConnection => Server.Connection();

    protected override string KnownProjectKey => "DEMO";

    protected override string KnownOpenIssueId
        => Server.JiraIdOf(DemoIssues().First(issue => !issue.IsDone).Key);

    protected override string KnownIssueKey => DemoIssues()[0].Key;

    protected override string ProjectWithoutSprintsKey => "SMALL";

    protected override string KnownPersonQuery => "Olena";

    protected override string KnownPersonAccountId => "acc-1";

    protected override (string Query, string AccountId)? KnownBot => ("Automation", "bot-automation");

    protected override IReadOnlyList<(ConnectionInfo Connection, string ExpectedCode)> FailureScenarios =>
    [
        (Server.Connection(JiraDatasetServer.RejectedEmail), TrackerErrors.CredentialsRejectedCode),
        (Server.Connection(JiraDatasetServer.ForbiddenEmail), TrackerErrors.PermissionDeniedCode),
        (Server.Connection(JiraDatasetServer.DeniedEmail), TrackerErrors.CredentialsRejectedCode),
        (Server.Connection(JiraDatasetServer.DownEmail), TrackerErrors.UnavailableCode),
        (Server.Connection(JiraDatasetServer.RateLimitedEmail), TrackerErrors.RateLimitedCode),
    ];

    private static IReadOnlyList<TrackerIssue> DemoIssues() => StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "DEMO").Issues;

    // ---- Specific to Jira

    [Fact]
    public void Capabilities_AreTheDocumentedOnes()
        => CreateAdapter().Capabilities.ShouldBe(new TrackerCapabilities(false, true, true, false, 100, CanCreateIssues: true, SupportsBacklog: true));

    [Fact]
    public async Task TestConnection_Success_ReportsTheSiteTitleAndTheCloudId_NothingAboutThePerson()
    {
        var result = await CreateAdapter().TestConnectionAsync(ValidConnection, Ct);

        result.Value.ShouldBe(new ConnectionCheck("11111111-2222-3333-4444-555555555555", "Jira Mock Site"));
    }

    [Fact]
    public async Task BuildIssueUrl_AppendsBrowseAndTheKey()
    {
        var url = CreateAdapter().BuildIssueUrl(Server.Connection(), "DEMO", "DEMO-7");

        url.ToString().ShouldBe($"{Server.Url.TrimEnd('/')}/browse/DEMO-7");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task GetIssueByKey_AKeyOfAnotherProject_IsNotFoundInThisOne()
    {
        var smallKey = StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "SMALL").Issues[0].Key;

        var result = await CreateAdapter().GetIssueByKeyAsync(ValidConnection, "DEMO", smallKey, Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.ShouldBeNull();
    }

    [Fact]
    public async Task FindPersons_InactivePeople_AreLeftOut()
    {
        var result = await CreateAdapter().FindPersonsAsync(ValidConnection, "Olena", Ct);

        result.Value.Select(hit => hit.ExternalAccountId).ShouldBe(["acc-1"]);
    }

    /// <summary>
    /// The issues of SMALL read through Jira equal the issues of the demo tracker in everything that Jira can show: the current fields, the
    /// status chain, the initial status, story points, bots and the changes of status, assignee and story points (plan 08, test 14).
    /// </summary>
    [Fact]
    public async Task Small_EveryIssue_ReadThroughJira_EqualsTheDemoTrackerOne()
    {
        var adapter = CreateAdapter();
        var small = StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "SMALL");

        var result = await adapter.GetIssuesWithHistoryAsync(ValidConnection, "SMALL", [.. small.Issues.Select(issue => Server.JiraIdOf(issue.Key))], Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Count.ShouldBe(small.Issues.Count);

        foreach (var fromJira in result.Value)
        {
            var expected = small.Issues.Single(issue => issue.Key == fromJira.Key);

            fromJira.IssueType.ShouldBe(expected.IssueType, fromJira.Key);
            fromJira.Priority.ShouldBe(expected.Priority, fromJira.Key);
            fromJira.Summary.ShouldBe(expected.Summary, fromJira.Key);
            fromJira.DescriptionPlain.ShouldBe(expected.DescriptionPlain, fromJira.Key);
            fromJira.Components.ShouldBe(expected.Components, fromJira.Key);
            fromJira.Labels.ShouldBe(expected.Labels, fromJira.Key);
            fromJira.CreatedAt.ShouldBe(expected.CreatedAt, fromJira.Key);
            fromJira.UpdatedAt.ShouldBe(expected.UpdatedAt, fromJira.Key);
            fromJira.Resolution.ShouldBe(expected.Resolution, fromJira.Key);
            fromJira.OriginalEstimateMinutes.ShouldBe(expected.OriginalEstimateMinutes, fromJira.Key);
            fromJira.TimeSpentMinutes.ShouldBe(expected.TimeSpentMinutes, fromJira.Key);
            fromJira.StoryPoints.ShouldBe(expected.StoryPoints, fromJira.Key);
            fromJira.InitialStoryPoints.ShouldBe(expected.InitialStoryPoints, fromJira.Key);
            fromJira.IsDone.ShouldBe(expected.IsDone, fromJira.Key);
            fromJira.CompletedAt.ShouldBe(expected.CompletedAt, fromJira.Key);
            fromJira.CompletionBeforeCreated.ShouldBeFalse(fromJira.Key);
            fromJira.InitialAssigneeId.ShouldBe(expected.InitialAssigneeId, fromJira.Key);
            fromJira.BotAccountIds.Order().ShouldBe(expected.BotAccountIds.Order(), fromJira.Key);
            fromJira.Snapshot.IssueType.ShouldBe(expected.Snapshot.IssueType, fromJira.Key);
            fromJira.Snapshot.Summary.ShouldBe(expected.Snapshot.Summary, fromJira.Key);
            fromJira.SnapshotQuality.ShouldBe(Planner.Domain.Issues.SnapshotQuality.Reliable, fromJira.Key);

            Followed(fromJira).ShouldBe(Followed(expected), fromJira.Key);
        }
    }

    [Fact]
    public async Task Demo_TheHistoryOfTheFirstHundredIssues_EqualsTheDemoTrackerOne_InIsoAndEpochForms()
    {
        var adapter = CreateAdapter();
        var demo = StandardFakeDataSource.Dataset.Projects.Single(project => project.Key == "DEMO");
        var sample = demo.Issues.Take(100).ToList();

        var result = await adapter.GetIssuesWithHistoryAsync(ValidConnection, "DEMO", [.. sample.Select(issue => Server.JiraIdOf(issue.Key))], Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        foreach (var fromJira in result.Value)
        {
            var expected = sample.Single(issue => issue.Key == fromJira.Key);
            Followed(fromJira).ShouldBe(Followed(expected), fromJira.Key);
            fromJira.InitialAssigneeId.ShouldBe(expected.InitialAssigneeId, fromJira.Key);
            fromJira.BotAccountIds.Order().ShouldBe(expected.BotAccountIds.Order(), fromJira.Key);
        }
    }

    /// <summary>The changes both trackers have: assignee, story points (not the no-op edit by the bot that shows it to Jira's reader) (the id of the field differs, the moment and the values do not).</summary>
    private static IReadOnlyList<(DateTimeOffset At, string Field, string? FromId, string? From, string? ToId, string? To, string? AuthorId)> Followed(TrackerIssue issue)
        => [.. issue.Changes
            .Where(change => change.Field is TrackerFields.Assignee or TrackerFields.StoryPoints && !(change.AuthorId is not null && issue.BotAccountIds.Contains(change.AuthorId)))
            .Select(change => (change.At, change.Field, change.FromId, change.From, change.ToId, change.To, change.AuthorId))];
}
