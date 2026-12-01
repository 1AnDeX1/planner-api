using System.Globalization;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>
/// Plan 22: how the adapter reads chosen issues of a live site, for the checklist of <c>docs/jira-smoke.md</c> (the assignee since creation,
/// the history of labels and components, story points, sub-tasks). Run with <c>--filter-trait "Category=ManualJiraIssues"</c>, the settings of
/// the other manual tests and <c>JIRA_CHECK_KEYS</c> (keys separated by commas). It reads only and prints no account id and no name.
/// </summary>
[Trait("Category", "ManualJiraIssues")]
public class ManualJiraIssueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Say(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    private static string Number<T>(T? value)
        where T : struct, IFormattable
        => value?.ToString(null, CultureInfo.InvariantCulture) ?? "-";

    [ManualJiraFact]
    public async Task TheGivenIssues_AsTheAdapterReadsThem()
    {
        var keys = (Environment.GetEnvironmentVariable("JIRA_CHECK_KEYS") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.SkipWhen(keys.Length == 0, "Set JIRA_CHECK_KEYS to the keys of the issues to read.");
        using var harness = Harness.Create();

        foreach (var key in keys)
        {
            var result = await harness.Adapter.GetIssueByKeyAsync(ManualJiraSettings.Connection!, ManualJiraSettings.ProjectKey!, key, Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            var issue = result.Value.ShouldNotBeNull(key);

            Say($"{key} [{issue.IssueType}] done={issue.IsDone} completed={issue.CompletedAt is not null} parent={issue.ParentKey ?? "-"}");
            Say(string.Create(
                CultureInfo.InvariantCulture,
                $"  time spent={Number(issue.TimeSpentMinutes)} estimate={Number(issue.OriginalEstimateMinutes)}; story points={Number(issue.StoryPoints)} initial={Number(issue.InitialStoryPoints)}"));
            Say($"  now: components [{string.Join(',', issue.Components)}] labels [{string.Join(',', issue.Labels)}]");
            Say($"  at creation ({issue.SnapshotQuality}): components [{string.Join(',', issue.Snapshot.Components)}] labels [{string.Join(',', issue.Snapshot.Labels)}]");
            Say($"  assignee since creation: {(issue.InitialAssigneeId is null ? "nobody" : "somebody")}; bots: {issue.BotAccountIds.Count}");
            foreach (var change in issue.Changes)
            {
                var values = change.Field == TrackerFields.Assignee
                    ? $"{(change.FromId is null ? "nobody" : change.FromId == issue.InitialAssigneeId ? "the assignee since creation" : "somebody")} -> {(change.ToId is null ? "nobody" : "somebody")}"
                    : $"[{change.From}] -> [{change.To}]";
                Say($"  change {change.Field}: {values}");
            }
        }
    }
}
