using System.Text.Json;
using System.Text.Json.Nodes;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>
/// Plan 22: the answers of a live Jira Cloud site, recorded on 2026-11-29 (<c>fixtures/jira/live-*.json</c>; people and the site replaced).
/// What they show that the hand-written fixtures did not: <c>created</c> of an edit as epoch milliseconds, edits listed newest first, items
/// without <c>to</c>/<c>toString</c> when there is no new value, a replaced component as two items of one edit, both Story Points fields.
/// </summary>
public class RecordedLiveAnswersTests
{
    private const string Person = "000000:00000000-0000-0000-0000-000000000001";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyDictionary<string, TrackerIssue>> Load(Harness harness)
    {
        var fields = Fixtures.Items("live-fields.json");
        using var stub = new StubJira()
            .OnJson("GET", "/rest/api/3/project/PT2", 200, new JsonObject { ["id"] = "10000", ["key"] = "PT2" })
            .OnJson("GET", "/rest/api/3/field", 200, fields.DeepClone())
            .OnJson("POST", "/rest/api/3/issue/bulkfetch", 200, Fixtures.Json("live-bulkfetch.json"))
            .OnJson("POST", "/rest/api/3/changelog/bulkfetch", 200, Fixtures.Json("live-changelog-bulkfetch.json"));

        var result = await harness.Adapter.GetIssuesWithHistoryAsync(
            Harness.Connection(stub.Url), "PT2", ["10005", "10127", "10128", "10130", "10131"], Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value.ToDictionary(issue => issue.Key, StringComparer.Ordinal);
    }

    [Fact]
    public async Task AnAssigneeGivenAtCreation_LeavesNoEdit_AndIsTheAssigneeSinceCreation()
    {
        using var harness = Harness.Create();

        var issue = (await Load(harness))["PT2-124"];

        issue.Changes.ShouldBeEmpty();
        issue.InitialAssigneeId.ShouldBe(Person);
        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reliable);
    }

    [Fact]
    public async Task TheEditsOfLabelsComponentsAndAssignee_AreReadInOrder_AndTheSnapshotIsRebuilt()
    {
        using var harness = Harness.Create();

        var issue = (await Load(harness))["PT2-125"];

        issue.Changes.Select(c => (c.Field, c.From, c.To)).ShouldBe(
        [
            (TrackerFields.Assignee, null, null),
            (TrackerFields.Labels, string.Empty, "x1,x2"),
            (TrackerFields.Labels, "x1,x2", "x2"),
            (TrackerFields.Components, string.Empty, "api"),
            (TrackerFields.Components, "api", "auth"),
        ]);
        issue.Changes[0].FromId.ShouldBe(Person);
        issue.Changes[0].ToId.ShouldBeNull();
        issue.InitialAssigneeId.ShouldBe(Person);
        issue.Components.ShouldBe(["auth"]);
        issue.Labels.ShouldBe(["x2"]);
        issue.Snapshot.Components.ShouldBeEmpty();
        issue.Snapshot.Labels.ShouldBeEmpty();
        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reconstructed);
    }

    [Fact]
    public async Task AParentAndItsSubTask_HaveEachTheirOwnLoggedTime_AndNoResolution()
    {
        using var harness = Harness.Create();

        var issues = await Load(harness);

        issues["PT2-127"].TimeSpentMinutes.ShouldBe(120);
        issues["PT2-128"].TimeSpentMinutes.ShouldBe(180);
        issues["PT2-128"].ParentKey.ShouldBe("PT2-127");
        issues["PT2-128"].Resolution.ShouldBeNull();
        issues["PT2-128"].CompletedAt.ShouldNotBeNull("a move to done without a resolution: the date the status category changed");
        issues["PT2-2"].OriginalEstimateMinutes.ShouldBe(630);
        issues["PT2-2"].TimeSpentMinutes.ShouldBe(60);
        issues.Values.ShouldAllBe(i => i.StoryPoints == null && i.InitialStoryPoints == null);
    }

    [Fact]
    public async Task StoryPointsOfACompanyManagedProject_AreReadFromTheFieldOfTheBoard_WithBothEdits()
    {
        using var harness = Harness.Create();
        using var stub = new StubJira()
            .OnJson("GET", "/rest/api/3/project/PT2", 200, new JsonObject { ["id"] = "10000", ["key"] = "PT2" })
            .OnJson("GET", "/rest/api/3/field", 200, Fixtures.Items("live-fields.json").DeepClone())
            .OnJson("POST", "/rest/api/3/issue/bulkfetch", 200, Fixtures.Json("live-storypoints-bulkfetch.json"))
            .OnJson("POST", "/rest/api/3/changelog/bulkfetch", 200, Fixtures.Json("live-storypoints-changelog.json"));

        var result = await harness.Adapter.GetIssuesWithHistoryAsync(Harness.Connection(stub.Url), "PT2", ["10129"], Ct);

        var issue = result.Value.ShouldHaveSingleItem();
        issue.StoryPoints.ShouldBe(5m, "\"Story Points\" holds the value; \"Story point estimate\" of the same site is empty");
        issue.InitialStoryPoints.ShouldBeNull("they were set after the creation");
        issue.Changes.Select(c => (c.Field, c.FieldId, c.From, c.To)).ShouldBe(
        [
            (TrackerFields.StoryPoints, "customfield_10038", null, "3"),
            (TrackerFields.StoryPoints, "customfield_10038", "3", "5"),
        ]);
    }

    [Fact]
    public async Task OfThePeopleInTheAnswers_OnlyTheAccountIdReachesTheModel()
    {
        using var harness = Harness.Create();

        var model = JsonSerializer.Serialize((await Load(harness)).Values);

        model.ShouldNotContain("Recorded Person");
        model.ShouldNotContain("person@example.invalid");
        harness.Logs.Records.ShouldAllBe(record => !record.Contains("Recorded Person") && !record.Contains("person@example.invalid"));
    }
}
