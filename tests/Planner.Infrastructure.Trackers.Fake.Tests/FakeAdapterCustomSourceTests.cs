using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>
/// The adapter on small hand-cut data sources: the situations plan 06 (import) has to survive — an issue that was reopened,
/// removed or added between two runs — and the scenario hosts of the new methods.
/// </summary>
public class FakeAdapterCustomSourceTests
{
    private static readonly DateTimeOffset Noon = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ConnectionInfo On(string host) => new(TrackerType.Fake, $"https://{host}", null, new NoCredentials());

    private static readonly ConnectionInfo Demo = On("demo.fake.local");

    private static async Task<List<string>> AllCompletedIds(FakeTrackerAdapter adapter, string projectKey, DateTimeOffset? since = null)
    {
        var ids = new List<string>();
        string? token = null;
        do
        {
            var page = await adapter.ListCompletedIssueIdsAsync(Demo, projectKey, since, token, Ct);
            page.IsSuccess.ShouldBeTrue(page.Error?.Code);
            ids.AddRange(page.Value.Ids);
            token = page.Value.NextPageToken;
        }
        while (token is not null);

        return ids;
    }

    [Fact]
    public async Task ListCompleted_ReopenedIssue_IsNoLongerListed_ButStillReturnedByHistory()
    {
        var reopenedKey = DatasetAccess.Completed("DEMO").First().Key;
        var source = FakeSourceBuilder.FromStandard().Reopen("DEMO", reopenedKey, new DateTimeOffset(2026, 9, 20, 10, 0, 0, TimeSpan.Zero));
        var adapter = new FakeTrackerAdapter(source);
        var externalId = source.Projects.Single(p => p.Key == "DEMO").Issues.Single(i => i.Key == reopenedKey).ExternalId;

        var ids = await AllCompletedIds(adapter, "DEMO");
        var fetched = await adapter.GetIssuesWithHistoryAsync(Demo, "DEMO", [externalId], Ct);

        ids.Count.ShouldBe(699);
        ids.ShouldNotContain(externalId);
        var issue = fetched.Value.ShouldHaveSingleItem();
        issue.CurrentStatusCategory.ShouldBe(TrackerCategory.InProgress);
        issue.Changes.Last(change => change.Field == TrackerFields.Status).ToId.ShouldBe("2");
    }

    [Fact]
    public async Task ListCompleted_RemovedIssue_DisappearsFromBothMethods()
    {
        var removed = DatasetAccess.Completed("DEMO").First();
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.FromStandard().Remove("DEMO", removed.Key));

        var ids = await AllCompletedIds(adapter, "DEMO");
        var fetched = await adapter.GetIssuesWithHistoryAsync(Demo, "DEMO", [removed.ExternalId], Ct);

        ids.ShouldNotContain(removed.ExternalId);
        fetched.Value.ShouldBeEmpty();
    }

    [Fact]
    public async Task ListCompleted_NewIssue_IsListedLast_WhenItIsTheMostRecentlyUpdated()
    {
        // Updated after the anchor, so after every issue of the standard data.
        var added = FakeSourceBuilder.Completed("DEMO", 9001, new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero));
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.FromStandard().Add("DEMO", added));

        var ids = await AllCompletedIds(adapter, "DEMO");

        ids.Count.ShouldBe(701);
        ids[^1].ShouldBe(added.ExternalId);
    }

    [Fact]
    public async Task ListCompleted_250Issues_ArriveInPagesOf100WithTheLastTokenNull()
    {
        var issues = Enumerable.Range(1, 250).Select(n => FakeSourceBuilder.Completed("MINI", n, Noon.AddHours(n))).ToArray();
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.With("MINI", issues));

        var first = await adapter.ListCompletedIssueIdsAsync(Demo, "MINI", null, null, Ct);
        var second = await adapter.ListCompletedIssueIdsAsync(Demo, "MINI", null, first.Value.NextPageToken, Ct);
        var third = await adapter.ListCompletedIssueIdsAsync(Demo, "MINI", null, second.Value.NextPageToken, Ct);

        first.Value.Ids.Count.ShouldBe(100);
        second.Value.Ids.Count.ShouldBe(100);
        third.Value.Ids.Count.ShouldBe(50);
        first.Value.NextPageToken.ShouldNotBeNull();
        second.Value.NextPageToken.ShouldNotBeNull();
        third.Value.NextPageToken.ShouldBeNull();
        first.Value.Ids.Concat(second.Value.Ids).Concat(third.Value.Ids).ShouldBe(issues.Select(issue => issue.ExternalId));
    }

    [Fact]
    public async Task ListCompleted_ExactlyOnePage_HasNoNextToken()
    {
        var issues = Enumerable.Range(1, 100).Select(n => FakeSourceBuilder.Completed("MINI", n, Noon.AddHours(n))).ToArray();
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.With("MINI", issues));

        var page = await adapter.ListCompletedIssueIdsAsync(Demo, "MINI", null, null, Ct);

        page.Value.Ids.Count.ShouldBe(100);
        page.Value.NextPageToken.ShouldBeNull();
    }

    [Fact]
    public async Task ListCompleted_NoCompletedIssues_IsAnEmptyLastPage()
    {
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.With("MINI", FakeSourceBuilder.Open("MINI", 1, Noon)));

        var page = await adapter.ListCompletedIssueIdsAsync(Demo, "MINI", null, null, Ct);

        page.IsSuccess.ShouldBeTrue();
        page.Value.Ids.ShouldBeEmpty();
        page.Value.NextPageToken.ShouldBeNull();
    }

    [Fact]
    public async Task ListCompleted_UpdatedSince_IsInclusive_AndOrderedByUpdatedAtThenExternalId()
    {
        // Three issues updated at the very same moment must come out in the order of their ids.
        var issues = new[]
        {
            FakeSourceBuilder.Completed("MINI", 3, Noon),
            FakeSourceBuilder.Completed("MINI", 1, Noon),
            FakeSourceBuilder.Completed("MINI", 2, Noon),
            FakeSourceBuilder.Completed("MINI", 4, Noon.AddMinutes(-1)),
            FakeSourceBuilder.Completed("MINI", 5, Noon.AddMinutes(1)),
        };
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.With("MINI", issues));

        var all = await AllCompletedIds(adapter, "MINI");
        var since = await AllCompletedIds(adapter, "MINI", Noon);

        all.ShouldBe(["30004", "30001", "30002", "30003", "30005"]);
        since.ShouldBe(["30001", "30002", "30003", "30005"]);
    }

    [Fact]
    public async Task ListCompleted_AnUnknownPageToken_IsABadResponse()
    {
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.FromStandard());

        foreach (var token in new[] { "not base64!", Convert.ToBase64String("abc"u8.ToArray()), Convert.ToBase64String("-5"u8.ToArray()) })
        {
            var page = await adapter.ListCompletedIssueIdsAsync(Demo, "DEMO", null, token, Ct);

            page.IsFailure.ShouldBeTrue(token);
            page.Error!.Code.ShouldBe(TrackerErrors.BadResponseCode, token);
        }
    }

    [Fact]
    public async Task GetIssuesWithHistory_RepeatedAndUnknownIds_ReturnEachFoundIssueOnce()
    {
        var one = DatasetAccess.Completed("DEMO").First();
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.FromStandard());

        var result = await adapter.GetIssuesWithHistoryAsync(Demo, "DEMO", [one.ExternalId, "999999", one.ExternalId, ""], Ct);

        result.Value.Select(issue => issue.ExternalId).ShouldBe([one.ExternalId]);
    }

    [Fact]
    public async Task GetIssuesWithHistory_AnIdOfAnotherProject_IsNotFound()
    {
        // SMALL has ids 10001..10018, DEMO 10001..10715: an id is looked up in the asked project only.
        var onlyInDemo = DatasetAccess.Project("DEMO").Issues.First(issue => int.Parse(issue.ExternalId, System.Globalization.CultureInfo.InvariantCulture) > 10100).ExternalId;
        var adapter = new FakeTrackerAdapter(FakeSourceBuilder.FromStandard());

        var inSmall = await adapter.GetIssuesWithHistoryAsync(Demo, "SMALL", [onlyInDemo], Ct);
        var inDemo = await adapter.GetIssuesWithHistoryAsync(Demo, "DEMO", [onlyInDemo], Ct);

        inSmall.Value.ShouldBeEmpty();
        inDemo.Value.ShouldHaveSingleItem().Key.ShouldStartWith("DEMO-");
    }

    [Fact]
    public async Task GetIssuesWithHistory_NoIds_IsAnEmptyList()
    {
        var result = await new FakeTrackerAdapter().GetIssuesWithHistoryAsync(Demo, "DEMO", [], Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBeEmpty();
    }

    [Fact]
    public async Task NewMethods_Cancellation_IsNotTurnedIntoAResult()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var adapter = new FakeTrackerAdapter();

        await Should.ThrowAsync<OperationCanceledException>(() => adapter.ListCompletedIssueIdsAsync(Demo, "DEMO", null, null, cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => adapter.GetIssuesWithHistoryAsync(Demo, "DEMO", ["10001"], cancelled.Token));
    }

    [Fact]
    public async Task FlakyHost_FailsOnlyTheSecondHistoryCall_AndResetScenariosStartsOver()
    {
        var adapter = new FakeTrackerAdapter();
        var flaky = On("flaky.fake.local");
        var id = DatasetAccess.Completed("DEMO").First().ExternalId;

        async Task<Result<IReadOnlyList<TrackerIssue>>> Call() => await adapter.GetIssuesWithHistoryAsync(flaky, "DEMO", [id], Ct);

        (await Call()).IsSuccess.ShouldBeTrue();
        var second = await Call();
        second.IsFailure.ShouldBeTrue();
        second.Error!.Code.ShouldBe(TrackerErrors.UnavailableCode);
        second.Error.Type.ShouldBe(ErrorType.ExternalService);
        (await Call()).IsSuccess.ShouldBeTrue();
        (await Call()).IsSuccess.ShouldBeTrue();

        adapter.ResetScenarios();

        (await Call()).IsSuccess.ShouldBeTrue();
        (await Call()).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task FlakyHost_OtherCallsAreNotCounted_AndAreNeverFailed()
    {
        var adapter = new FakeTrackerAdapter();
        var flaky = On("flaky.fake.local");
        var id = DatasetAccess.Completed("DEMO").First().ExternalId;

        (await adapter.TestConnectionAsync(flaky, Ct)).IsSuccess.ShouldBeTrue();
        (await adapter.ListProjectsAsync(flaky, Ct)).IsSuccess.ShouldBeTrue();
        (await adapter.ListCompletedIssueIdsAsync(flaky, "DEMO", null, null, Ct)).IsSuccess.ShouldBeTrue();
        (await adapter.ListCompletedIssueIdsAsync(flaky, "DEMO", null, null, Ct)).IsSuccess.ShouldBeTrue();
        (await adapter.GetIssuesWithHistoryAsync(flaky, "DEMO", [id], Ct)).IsSuccess.ShouldBeTrue();
        (await adapter.GetIssuesWithHistoryAsync(flaky, "DEMO", [id], Ct)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task FlakyHost_TheCounterBelongsToTheAdapterInstance()
    {
        var flaky = On("flaky.fake.local");
        var id = DatasetAccess.Completed("DEMO").First().ExternalId;
        var first = new FakeTrackerAdapter();
        var second = new FakeTrackerAdapter();

        (await first.GetIssuesWithHistoryAsync(flaky, "DEMO", [id], Ct)).IsSuccess.ShouldBeTrue();
        (await second.GetIssuesWithHistoryAsync(flaky, "DEMO", [id], Ct)).IsSuccess.ShouldBeTrue();
        (await first.GetIssuesWithHistoryAsync(flaky, "DEMO", [id], Ct)).IsFailure.ShouldBeTrue();
        (await second.GetIssuesWithHistoryAsync(flaky, "DEMO", [id], Ct)).IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task StandardDataset_IsNotChangedByTheBuilder()
    {
        var before = DatasetAccess.Completed("DEMO").Count();
        var key = DatasetAccess.Completed("DEMO").First().Key;

        _ = FakeSourceBuilder.FromStandard().Reopen("DEMO", key, Noon).Remove("DEMO", DatasetAccess.Completed("DEMO").Last().Key);

        DatasetAccess.Completed("DEMO").Count().ShouldBe(before);
        (await new FakeTrackerAdapter().ListProjectsAsync(Demo, Ct)).Value.Count.ShouldBe(2);
    }
}
