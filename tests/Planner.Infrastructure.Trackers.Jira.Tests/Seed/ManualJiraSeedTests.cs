using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.JiraSeed;

namespace Planner.Infrastructure.Trackers.Jira.Tests.Seed;

/// <summary>
/// Plan 22, step 2 on the level of the adapter: the live project holds what the seed tool created, as the adapter reads it. It prints
/// aggregates only. Run like the other manual test (<c>--filter-trait "Category=ManualJiraSeed"</c>), with the project of the seed in
/// <c>JIRA_PROJECT_KEY</c>; <c>JIRA_SEED_COUNT</c> when the seed used another count than 120.
/// </summary>
[Trait("Category", "ManualJiraSeed")]
public class ManualJiraSeedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Say(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    private static string Content(string type, string summary, string description, IEnumerable<string> components, IEnumerable<string> labels, int? estimate, int? spent)
        => string.Join(
            '|',
            type,
            summary,
            description,
            string.Join(',', components.Order(StringComparer.Ordinal)),
            string.Join(',', labels.Order(StringComparer.Ordinal)),
            estimate,
            spent);

    private static string Content(SeedIssue i)
        => Content(i.IssueType, i.Summary, i.Description, i.Components, i.Labels, i.OriginalEstimateMinutes, i.TimeSpentMinutes);

    private static string Content(TrackerIssue i)
        => Content(i.IssueType, i.Summary, i.DescriptionPlain, i.Components, i.Labels, i.OriginalEstimateMinutes, i.TimeSpentMinutes);

    [ManualJiraFact]
    public async Task TheSeededProject_ReadByTheAdapter_HoldsThePlan()
    {
        var count = int.TryParse(Environment.GetEnvironmentVariable("JIRA_SEED_COUNT"), out var given) ? given : SeedPlan.DefaultCount;
        var plan = SeedPlan.Build(count);
        var connection = ManualJiraSettings.Connection!;
        var project = ManualJiraSettings.ProjectKey!;
        using var harness = Harness.Create();

        var ids = new List<string>();
        string? token = null;
        do
        {
            var page = await harness.Adapter.ListCompletedIssueIdsAsync(connection, project, null, token, Ct);
            page.IsSuccess.ShouldBeTrue(page.Error?.Code);
            ids.AddRange(page.Value.Ids);
            token = page.Value.NextPageToken;
        }
        while (token is not null);

        var read = await harness.Adapter.GetIssuesWithHistoryAsync(connection, project, ids, Ct);
        read.IsSuccess.ShouldBeTrue(read.Error?.Code);

        // Pair every issue of the plan with an issue of Jira of the same content (the numbers of the keys do not matter).
        var open = read.Value.GroupBy(Content, StringComparer.Ordinal).ToDictionary(g => g.Key, g => new Queue<TrackerIssue>(g), StringComparer.Ordinal);
        var pairs = new List<(SeedIssue Planned, TrackerIssue Found)>();
        foreach (var planned in plan.Issues)
        {
            if (open.TryGetValue(Content(planned), out var queue) && queue.Count > 0)
            {
                pairs.Add((planned, queue.Dequeue()));
            }
        }

        var found = pairs.Select(p => p.Found).ToList();
        var judged = found
            .Select(i => (Issue: i, Target: TargetTimeResolver.Resolve(i.TimeSpentMinutes, i.OriginalEstimateMinutes)))
            .Select(x => (x.Issue, x.Target, Verdict: EligibilityPolicy.Evaluate(
                new IssueFacts(x.Issue.IsDone, x.Issue.CompletedAt, x.Target?.Minutes, x.Issue.Resolution, x.Issue.SnapshotQuality), EligibilitySettings.Default)))
            .ToList();
        var eligible = judged.Where(x => x.Verdict.IsEligible).ToList();

        Say($"completed issues in the project: {read.Value.Count}; planned: {plan.Count}; found with equal type, texts, components, labels and times: {pairs.Count}");
        Say($"eligible: {eligible.Count} (worklog {eligible.Count(x => x.Target!.Source == TargetSource.Worklog)}, estimate {eligible.Count(x => x.Target!.Source == TargetSource.Estimate)})");
        Say($"not eligible: {string.Join(", ", judged.Where(x => !x.Verdict.IsEligible).GroupBy(x => x.Verdict.Reason).Select(g => $"{g.Key} {g.Count()}"))}");
        Say($"eligible by type: {string.Join(", ", eligible.GroupBy(x => x.Issue.IssueType).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"))}");
        Say($"resolution given: {found.Count(i => i.Resolution is not null)}; completion date: {found.Count(i => i.CompletedAt is not null)}; before creation: {found.Count(i => i.CompletionBeforeCreated)}");
        Say($"snapshot: {string.Join(", ", found.GroupBy(i => i.SnapshotQuality).Select(g => $"{g.Key} {g.Count()}"))}; snapshot equals current: {found.Count(i => i.Snapshot.Summary == i.Summary && i.Snapshot.IssueType == i.IssueType && i.Snapshot.Components.SequenceEqual(i.Components) && i.Snapshot.Labels.SequenceEqual(i.Labels))}");
        Say($"assignee since creation: {found.Count(i => i.InitialAssigneeId is not null)}; story points: {found.Count(i => i.StoryPoints is not null)}; with a bot: {found.Count(i => i.BotAccountIds.Count > 0)}");
        Say($"order of creation kept: {pairs.OrderBy(p => p.Found.CreatedAt).Select(p => p.Planned.SourceKey).SequenceEqual(plan.Issues.Select(i => i.SourceKey))}; order of completion kept: {pairs.OrderBy(p => p.Found.CompletedAt).Select(p => p.Planned.SourceKey).SequenceEqual(plan.InCompletionOrder.Select(i => i.SourceKey))}");

        pairs.Count.ShouldBe(plan.Count);
        found.ShouldAllBe(i => i.IsDone && i.CompletedAt != null);
    }
}
