using Microsoft.Extensions.Configuration;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>Where the manual tests find a live Jira: <c>JIRA_BASE_URL</c>, <c>JIRA_EMAIL</c>, <c>JIRA_TOKEN</c>, <c>JIRA_PROJECT_KEY</c> in the environment or in user-secrets.</summary>
public static class ManualJiraSettings
{
    public static ConnectionInfo? Connection { get; } = Load(out _);

    public static string? ProjectKey { get; } = Configuration()["JIRA_PROJECT_KEY"];

    private static IConfigurationRoot Configuration()
        => new ConfigurationBuilder()
            .AddUserSecrets(typeof(ManualJiraSettings).Assembly, optional: true)
            .AddEnvironmentVariables()
            .Build();

    private static ConnectionInfo? Load(out string? projectKey)
    {
        var settings = Configuration();
        projectKey = settings["JIRA_PROJECT_KEY"];
        var baseUrl = settings["JIRA_BASE_URL"];
        var email = settings["JIRA_EMAIL"];
        var token = settings["JIRA_TOKEN"];

        return string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(projectKey)
            ? null
            : Harness.Connection(baseUrl.TrimEnd('/'), email, token);
    }
}

/// <summary>A test that needs a live Jira: skipped when the four settings are not given (so it never runs in CI).</summary>
public sealed class ManualJiraFactAttribute : FactAttribute
{
    public ManualJiraFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null, [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (ManualJiraSettings.Connection is null)
        {
            Skip = "No live Jira configured: set JIRA_BASE_URL, JIRA_EMAIL, JIRA_TOKEN and JIRA_PROJECT_KEY (environment or dotnet user-secrets).";
        }
    }
}

/// <summary>
/// Plan 08, test 16: a smoke test against a real site. It prints <b>aggregates only</b> (counts, a distribution of the snapshot quality, flags):
/// no title, no description, no person, no key of an issue. Run with <c>--filter-trait "Category=ManualJira" --ignore-exit-code 8</c>.
/// </summary>
[Trait("Category", "ManualJira")]
public class ManualJiraTests
{
    private const int Pages = 3;
    private const int IssuesToRead = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Say(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    [ManualJiraFact]
    public async Task Smoke_ConnectionProjectsStatusesIdsAndIssues_PrintOnlyAggregates()
    {
        var connection = ManualJiraSettings.Connection!;
        var projectKey = ManualJiraSettings.ProjectKey!;
        using var harness = Harness.Create();
        var adapter = harness.Adapter;

        var check = await adapter.TestConnectionAsync(connection, Ct);
        check.IsSuccess.ShouldBeTrue(check.Error?.Code);
        Say($"connection: ok; cloudId given: {check.Value.ExternalTenantId is not null}; site title given: {check.Value.SiteName is not null}");

        var projects = await adapter.ListProjectsAsync(connection, Ct);
        projects.IsSuccess.ShouldBeTrue(projects.Error?.Code);
        Say($"projects: {projects.Value.Count}; the configured one is listed: {projects.Value.Any(project => project.Key == projectKey)}");

        var statuses = await adapter.ListStatusesAsync(connection, projectKey, Ct);
        statuses.IsSuccess.ShouldBeTrue(statuses.Error?.Code);
        Say("statuses: " + statuses.Value.Count + " (" + string.Join(", ", statuses.Value.GroupBy(status => status.Category).OrderBy(group => group.Key).Select(group => $"{group.Key}: {group.Count()}")) + ")");

        var ids = new List<string>();
        string? token = null;
        var sizes = new List<int>();
        for (var page = 0; page < Pages; page++)
        {
            var result = await adapter.ListCompletedIssueIdsAsync(connection, projectKey, null, token, Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            sizes.Add(result.Value.Ids.Count);
            ids.AddRange(result.Value.Ids);
            token = result.Value.NextPageToken;
            if (token is null)
            {
                break;
            }
        }

        Say($"completed ids: pages read {sizes.Count}, sizes [{string.Join(", ", sizes)}], distinct {ids.Distinct().Count()} of {ids.Count}, more pages: {token is not null}");
        ids.Count.ShouldBe(ids.Distinct().Count(), "an id must not be listed twice");

        var issues = await adapter.GetIssuesWithHistoryAsync(connection, projectKey, [.. ids.Take(IssuesToRead)], Ct);
        issues.IsSuccess.ShouldBeTrue(issues.Error?.Code);
        Report(issues.Value);

        if (issues.Value.Count > 0)
        {
            var byKey = await adapter.GetIssueByKeyAsync(connection, projectKey, issues.Value[0].Key.ToLowerInvariant(), Ct);
            Say($"issue by key (in lower case): found {byKey.Value is not null}");
        }
    }

    private static void Report(IReadOnlyList<TrackerIssue> issues)
    {
        var quality = string.Join(", ", issues.GroupBy(issue => issue.SnapshotQuality).OrderBy(group => group.Key).Select(group => $"{group.Key}: {group.Count()}"));
        var chains = issues.Count(StatusChainIsConsistent);
        var fields = string.Join(", ", issues.SelectMany(issue => issue.Changes).GroupBy(change => change.Field).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => $"{group.Key}: {group.Count()}"));

        Say($"issues read: {issues.Count}");
        Say($"snapshot quality: {quality}");
        Say($"status chain consistent: {chains} of {issues.Count}");
        Say($"story points field evidently found: {issues.Any(issue => issue.StoryPoints is not null || issue.InitialStoryPoints is not null)}; issues with story points: {issues.Count(issue => issue.StoryPoints is not null)}");
        Say($"issues with a bot among their edits: {issues.Count(issue => issue.BotAccountIds.Count > 0)}");
        Say($"issues with at least one assignee change: {issues.Count(issue => issue.Changes.Any(change => change.Field == TrackerFields.Assignee))}");
        Say($"changes by field: {fields}");
        Say($"issues with a description: {issues.Count(issue => issue.DescriptionPlain.Length > 0)}; with components: {issues.Count(issue => issue.Components.Count > 0)}; with labels: {issues.Count(issue => issue.Labels.Count > 0)}; with an estimate: {issues.Count(issue => issue.OriginalEstimateMinutes is not null)}");
        Say($"completed by category: {issues.Count(issue => issue.CurrentStatusCategory == TrackerCategory.Done)} of {issues.Count}");
        Say($"changes in UTC and in order: {issues.All(issue => issue.Changes.All(change => change.At.Offset == TimeSpan.Zero) && issue.Changes.Select(change => change.At).SequenceEqual(issue.Changes.Select(change => change.At).Order()))}");

        issues.Count.ShouldBeGreaterThan(0);
    }

    private static bool StatusChainIsConsistent(TrackerIssue issue)
    {
        var expected = issue.InitialStatus.ExternalId;
        foreach (var move in issue.Changes.Where(change => change.Field == TrackerFields.Status))
        {
            if (move.FromId != expected)
            {
                return false;
            }

            expected = move.ToId ?? string.Empty;
        }

        return expected == issue.CurrentStatus.ExternalId;
    }
}
