using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>
/// Plan 17 (UC-12): the backlog of the demo tracker is a layer of its own over the generated issues (whose fingerprints are pinned by
/// <see cref="FakeDatasetDeterminismTests"/>): twenty open issues of <c>DEMO</c> in a fixed order, some of them in a sprint.
/// </summary>
[Trait("UC", "UC-12")]
public class FakeBacklogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConnectionInfo Connection { get; } = new(TrackerType.Fake, "https://demo.fake.local", null, new NoCredentials());

    private static FakeProjectData Demo => DatasetAccess.Project("DEMO");

    private static async Task<TrackerBacklogPage> Search(
        string project = "DEMO", BacklogScope scope = BacklogScope.Backlog, string? text = null, IFakeDataSource? source = null)
    {
        var adapter = source is null ? new FakeTrackerAdapter() : new FakeTrackerAdapter(source);
        var result = await adapter.SearchOpenIssuesAsync(Connection, project, new BacklogQuery(scope, text, 0, 100), Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    [Fact]
    public async Task Demo_HasTwentyOpenIssues_TheGeneratedOnesAndFiveOfTheBacklog()
    {
        var page = await Search();

        page.Issues.Count.ShouldBe(20);
        Demo.Issues.Count(issue => !issue.IsDone).ShouldBe(15);
        Demo.Backlog.ExtraIssues.Select(issue => issue.Key).ShouldBe(["DEMO-716", "DEMO-717", "DEMO-718", "DEMO-719", "DEMO-720"]);
        Demo.Backlog.ExtraIssues.ShouldAllBe(issue => !issue.IsDone && issue.CompletedAt == null && issue.TimeSpentMinutes == null);
        Demo.Backlog.ExtraIssues.ShouldAllBe(issue => issue.CreatedAt < FakeDatasetSpec.AnchorDate && issue.UpdatedAt < FakeDatasetSpec.AnchorDate);
        Demo.AllIssues.Select(issue => issue.ExternalId).ShouldBeUnique();
    }

    [Fact]
    public async Task Demo_HasIssuesOfATypeTheHistoryDoesNotKnow_AndKnownTypesComponentsAndLabels()
    {
        var page = await Search();
        var history = Demo.Issues.Where(issue => issue.IsDone).ToList();
        var types = history.Select(issue => issue.IssueType).ToHashSet();
        var components = history.SelectMany(issue => issue.Components).ToHashSet();
        var labels = history.SelectMany(issue => issue.Labels).ToHashSet();

        page.Issues.Count(issue => !types.Contains(issue.IssueType)).ShouldBe(3);
        page.Issues.Where(issue => !types.Contains(issue.IssueType)).ShouldAllBe(issue => issue.IssueType == "Spike");
        page.Issues.Select(issue => issue.IssueType).Distinct().Count().ShouldBeGreaterThanOrEqualTo(3);
        page.Issues.SelectMany(issue => issue.Components).ShouldAllBe(component => components.Contains(component));
        page.Issues.SelectMany(issue => issue.Labels).ShouldAllBe(label => labels.Contains(label));
    }

    [Fact]
    public async Task Demo_SomeHaveAnEstimate_AndTheActiveSprintIsOnTopOfTheBacklog()
    {
        var all = (await Search()).Issues;
        var sprint = (await Search(scope: BacklogScope.ActiveSprint)).Issues;

        all.Count(issue => issue.OriginalEstimateMinutes is not null).ShouldBeInRange(1, 19);
        sprint.Count.ShouldBe(12, "the ten issues in progress and two of the backlog");
        sprint.Count(issue => issue.Status == "In Progress").ShouldBe(10);
        sprint.ShouldAllBe(issue => issue.SprintName == "Demo Sprint 12");
        all.Take(sprint.Count).Select(issue => issue.Key).ShouldBe(sprint.Select(issue => issue.Key));
        all.Skip(sprint.Count).ShouldAllBe(issue => issue.SprintName == null && issue.Status == "To Do");
    }

    [Fact]
    public void Demo_TheBacklogIsTheSameOnEveryGeneration_AndItsOrderIsNotTheOrderOfTheKeys()
    {
        var first = FakeDataset.Generate().Projects.Single(project => project.Key == "DEMO").Backlog;
        var second = FakeDataset.Generate().Projects.Single(project => project.Key == "DEMO").Backlog;

        second.Ranking.ShouldBe(first.Ranking);
        second.SprintKeys.Order().ShouldBe(first.SprintKeys.Order());
        first.Ranking.Count.ShouldBe(20);
        first.Ranking.ShouldBeUnique();
        string.Join(',', first.Ranking).ShouldNotBe(string.Join(',', first.Ranking.OrderBy(key => int.Parse(key[5..], System.Globalization.CultureInfo.InvariantCulture))));
    }

    [Fact]
    public async Task Small_HasItsOpenIssuesAndNoSprints()
    {
        var page = await Search("SMALL");

        page.Issues.Count.ShouldBe(3);
        DatasetAccess.Project("SMALL").Backlog.ShouldBe(FakeBacklog.None);
    }

    [Fact]
    public async Task Text_KeepsTitlesThatHoldEveryWord()
    {
        (await Search(text: "passkey  LOGIN")).Issues.Select(issue => issue.Key).ShouldBe(["DEMO-716"]);
        (await Search(text: "passkey export")).Issues.ShouldBeEmpty();
        (await Search(text: "ранжування")).Issues.Select(issue => issue.Key).ShouldContain("DEMO-717");
    }

    [Fact]
    public async Task ACompletedIssueLeavesTheBacklog_AndAReopenedOneComesAfterTheRankedOnes()
    {
        var open = Demo.Issues.First(issue => !issue.IsDone).Key;
        var done = Demo.Issues.First(issue => issue.IsDone).Key;
        var at = FakeDatasetSpec.AnchorDate;
        var source = FakeSourceBuilder.FromStandard().Complete("DEMO", open, at).Reopen("DEMO", done, at);

        var keys = (await Search(source: source)).Issues.Select(issue => issue.Key).ToList();

        keys.Count.ShouldBe(20);
        keys.ShouldNotContain(open);
        keys[^1].ShouldBe(done);
    }

    [Fact]
    public async Task TheIssuesOfTheBacklog_AreReadByKeyAndById_ButNeverListedAsCompleted()
    {
        var adapter = new FakeTrackerAdapter();
        var extra = Demo.Backlog.ExtraIssues[0];

        var byKey = await adapter.GetIssueByKeyAsync(Connection, "DEMO", "demo-716", Ct);
        var byId = await adapter.GetIssuesWithHistoryAsync(Connection, "DEMO", [extra.ExternalId], Ct);
        var completed = await adapter.ListCompletedIssueIdsAsync(Connection, "DEMO", extra.CreatedAt.AddDays(-1), null, Ct);

        byKey.Value.ShouldBe(extra);
        byId.Value.ShouldHaveSingleItem().ShouldBe(extra);
        completed.Value.Ids.ShouldNotContain(extra.ExternalId);
    }
}
