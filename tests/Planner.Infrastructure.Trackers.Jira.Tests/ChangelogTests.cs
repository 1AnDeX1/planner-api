using System.Globalization;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Issues;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;
using Planner.Infrastructure.Trackers.Jira.Mapping;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

public class ChangelogTests
{
    private static readonly StoryPointsField Points = new("customfield_10016", "Story point estimate");

    private static readonly System.Text.Json.JsonSerializerOptions WebOptions = new(System.Text.Json.JsonSerializerDefaults.Web);

    private static NormalizedChangelog Normalize(
        IEnumerable<JiraChangeHistory> histories, string[]? currentComponents = null, StoryPointsField? points = null)
        => JiraChangelogNormalizer.Normalize(histories, new NormalizationContext(points ?? Points, currentComponents ?? []));

    // ---- Normalizer

    [Fact]
    public void Status_Chain_IsOrderedByMomentAndKeepsIdsAndNames()
    {
        var result = Normalize(
        [
            B.History("3", "2026-03-03T09:00:00.000+0000", B.Status("3", "Code Review", "6", "Done")),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Status("1", "To Do", "2", "In Progress")),
            B.History("2", "2026-03-02T09:00:00.000+0000", B.Status("2", "In Progress", "3", "Code Review")),
        ]);

        result.Changes.Select(change => (change.Field, change.FromId, change.From, change.ToId, change.To)).ShouldBe(
        [
            ("status", "1", "To Do", "2", "In Progress"),
            ("status", "2", "In Progress", "3", "Code Review"),
            ("status", "3", "Code Review", "6", "Done"),
        ]);
        result.Changes.ShouldAllBe(change => change.FieldId == "status" && change.At.Offset == TimeSpan.Zero && change.AuthorId == "acc-1");
    }

    [Fact]
    public void Assignee_AssignedAndUnassigned_KeepOnlyAccountIds_NeverTheNames()
    {
        var result = Normalize(
        [
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Item("assignee", "assignee", null, null, "acc-7", "Olena Kovalenko")),
            B.History("2", "2026-03-02T09:00:00.000+0000", B.Item("assignee", "assignee", "acc-7", "Olena Kovalenko", null, null)),
        ]);

        result.Changes.Select(change => (change.FromId, change.From, change.ToId, change.To)).ShouldBe(
        [
            ((string?)null, (string?)null, "acc-7", (string?)null),
            ("acc-7", null, null, null),
        ]);
    }

    [Fact]
    public void StoryPoints_AreNumbersInTheInvariantCulture_WithoutTrailingZeros()
    {
        var result = Normalize(
        [
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Item("Story point estimate", "customfield_10016", null, "5.0", null, "8.0")),
            B.History("2", "2026-03-02T09:00:00.000+0000", B.Item("Story point estimate", "customfield_10016", null, "8.0", null, "2.50")),
            B.History("3", "2026-03-03T09:00:00.000+0000", B.Item("Story point estimate", "customfield_10016", null, "2.50", null, null)),
        ]);

        result.Changes.Select(change => (change.Field, change.FieldId, change.From, change.To)).ShouldBe(
        [
            ("storyPoints", "customfield_10016", "5", "8"),
            ("storyPoints", "customfield_10016", "8", "2.5"),
            ("storyPoints", "customfield_10016", "2.5", null),
        ]);
    }

    [Fact]
    public void StoryPoints_AreNotAffectedByTheCultureOfTheMachine()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("uk-UA");
        try
        {
            var result = Normalize([B.History("1", "2026-03-01T09:00:00.000+0000", B.Item("Story point estimate", "customfield_10016", null, "5.5", null, "13.0"))]);

            result.Changes.Single().From.ShouldBe("5.5");
            result.Changes.Single().To.ShouldBe("13");
            JiraChangelogNormalizer.NormalizeNumber("1,5").ShouldBeNull("a comma is not a decimal point in Jira's texts");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Labels_ChangeIsTheWholeSetBeforeAndAfter_SeparatedByCommas()
    {
        var result = Normalize([B.History("1", "2026-03-01T09:00:00.000+0000", B.Labels("beta alpha", "alpha beta gamma"))]);

        var change = result.Changes.Single();
        (change.Field, change.From, change.To).ShouldBe(("labels", "alpha,beta", "alpha,beta,gamma"));
    }

    [Fact]
    public void Components_ItemsOfOneEdit_AreGrouped_AndTheSetsAreFoundWalkingBackFromTheCurrentOne()
    {
        // now: DB, UI. The edit at the 2nd moment removed API and added DB; the one at the 1st added UI.
        var result = Normalize(
            [
                B.History("1", "2026-03-01T09:00:00.000+0000", B.ComponentAdded("UI")),
                B.History("2", "2026-03-02T09:00:00.000+0000", B.ComponentRemoved("API"), B.ComponentAdded("DB")),
            ],
            currentComponents: ["DB", "UI"]);

        result.Changes.Select(change => (change.Field, change.FieldId, change.From, change.To)).ShouldBe(
        [
            ("components", "components", "API", "API,UI"),
            ("components", "components", "API,UI", "DB,UI"),
        ]);
    }

    [Fact]
    public void Created_InIsoWithAnOffset_InIsoWithoutAColon_AndInEpochMilliseconds_AreTheSameMomentInUtc()
    {
        var moment = new DateTimeOffset(2026, 3, 1, 8, 15, 30, TimeSpan.Zero);
        var items = new[] { B.Status("1", "To Do", "2", "In Progress") };
        List<JiraChangeHistory> histories =
        [
            new("1", null, B.Text("2026-03-01T10:15:30.000+0200"), [.. items]),
            new("2", null, B.Text("2026-03-01T10:15:30.000+02:00"), [.. items]),
            new("3", null, B.Text("2026-03-01T08:15:30Z"), [.. items]),
            new("4", null, B.Epoch(moment), [.. items]),
            new("5", null, B.El($"\"{moment.ToUnixTimeMilliseconds()}\""), [.. items]),
        ];

        var result = Normalize(histories);

        result.Readable.ShouldBeTrue();
        result.Changes.Select(change => change.At).ShouldAllBe(at => at == moment);
    }

    [Fact]
    public void Item_WithoutAFieldId_IsFoundByTheNameOfTheField_AnyCase()
    {
        var result = Normalize(
        [
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Item("Story Point Estimate", null, null, "3.0", null, "5.0")),
            B.History("2", "2026-03-01T10:00:00.000+0000", B.Item("Component", null, null, null, "7", "UI")),
            B.History("3", "2026-03-01T11:00:00.000+0000", B.Item("STATUS", null, "1", "To Do", "2", "In Progress")),
            B.History("4", "2026-03-01T12:00:00.000+0000", B.Item("Issue Type", null, "1", "Task", "2", "Bug")),
        ],
        currentComponents: ["UI"]);

        result.Changes.Select(change => (change.Field, change.FieldId)).ShouldBe(
        [
            ("storyPoints", "customfield_10016"),
            ("components", "components"),
            ("status", "status"),
            ("issueType", "issuetype"),
        ]);
    }

    [Fact]
    public void SameMoment_IsOrderedByTheNumberOfTheEditNotItsText()
    {
        var result = Normalize(
        [
            B.History("10", "2026-03-01T09:00:00.000+0000", B.Status("2", "In Progress", "3", "Code Review")),
            B.History("9", "2026-03-01T09:00:00.000+0000", B.Status("1", "To Do", "2", "In Progress")),
        ]);

        result.Changes.Select(change => change.ToId).ShouldBe(["2", "3"]);
    }

    [Fact]
    public void FieldsThatAreNotFollowed_AreIgnored()
    {
        var result = Normalize(
        [
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Item("Fix Version", "fixVersions", null, null, "1", "v2")),
            B.History("2", "2026-03-01T09:30:00.000+0000", B.Item("Sprint", "customfield_10020", null, "S1", null, "S2")),
            B.History("3", "2026-03-01T10:00:00.000+0000", B.Item("Rank", null, null, null, null, "Ranked higher")),
            B.History("4", "2026-03-01T11:00:00.000+0000", B.Status("1", "To Do", "2", "In Progress")),
        ]);

        result.Changes.Single().Field.ShouldBe("status");
        result.Histories.Count.ShouldBe(1);
    }

    [Fact]
    public void Summary_PriorityResolutionAndType_KeepTheirTexts_AndDescriptionBecomesPlain()
    {
        var result = Normalize(
        [
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Summary("Old", "New")),
            B.History("2", "2026-03-01T10:00:00.000+0000", B.Item("priority", "priority", "3", "Medium", "2", "High")),
            B.History("3", "2026-03-01T11:00:00.000+0000", B.Item("resolution", "resolution", null, null, "10000", "Done")),
            B.History("4", "2026-03-01T12:00:00.000+0000", B.IssueType("Task", "Bug")),
            B.History("5", "2026-03-01T13:00:00.000+0000", B.Description("h1. Old\n* a", "*New* text [~accountid:abc]")),
        ]);

        result.Changes.Select(change => (change.Field, change.From, change.To)).ShouldBe(
        [
            ("summary", "Old", "New"),
            ("priority", "Medium", "High"),
            ("resolution", null, "Done"),
            ("issueType", "Task", "Bug"),
            ("description", "Old\na", "New text"),
        ]);
    }

    [Fact]
    public void AnEditThatCannotBePlacedInTime_MakesTheHistoryUnreadable_ButIsNotInvented()
    {
        var result = Normalize(
        [
            new JiraChangeHistory("1", null, B.Text("not a date"), [B.Status("1", "To Do", "2", "In Progress")]),
            B.History("2", "2026-03-01T10:00:00.000+0000", B.Status("2", "In Progress", "6", "Done")),
        ]);

        result.Readable.ShouldBeFalse();
        result.Changes.Single().ToId.ShouldBe("6");
    }

    [Fact]
    public void Authors_OfTypeApp_AreFoundAmongAllEdits()
    {
        var result = Normalize(
        [
            B.HistoryBy("1", "2026-03-01T09:00:00.000+0000", "bot-1", "app", B.Status("1", "To Do", "2", "In Progress")),
            B.HistoryBy("2", "2026-03-01T10:00:00.000+0000", "acc-3", "atlassian", B.Status("2", "In Progress", "6", "Done")),
            B.HistoryBy("3", "2026-03-01T11:00:00.000+0000", null, null, B.Summary("a", "b")),
        ]);

        result.AppAccountIds.ShouldBe(["bot-1"]);
        result.Changes.Select(change => change.AuthorId).ShouldBe(["bot-1", "acc-3", null]);
    }

    // ---- The snapshot "at creation", rebuilt backwards and checked forwards

    private static TrackerIssue Map(JiraIssue issue, params JiraChangeHistory[] histories)
    {
        var changelog = Normalize(histories, JiraIssueMapper.ComponentsOf(issue.Fields).ToArray());
        return JiraIssueMapper.Map(issue, changelog, Points, new HashSet<string>())!;
    }

    [Fact]
    public void Snapshot_WithoutAnyEditOfTheTrackedFields_IsTheCurrentState_AndReliable()
    {
        var issue = Map(B.Issue(summary: "Same", issueType: "Story", labels: ["a", "b"], components: ["UI"]),
            B.History("1", "2026-03-02T09:00:00.000+0000", B.Status("1", "To Do", "6", "Done")));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reliable);
        issue.Snapshot.IssueType.ShouldBe("Story");
        issue.Snapshot.Components.ShouldBe(["UI"]);
        issue.Snapshot.Labels.ShouldBe(["a", "b"]);
        issue.Snapshot.Summary.ShouldBe("Same");
        issue.Snapshot.Description.ShouldBeEmpty();
    }

    [Fact]
    public void Snapshot_AfterManyEdits_IsTheStateBeforeThem_AndReconstructed()
    {
        // At creation: type Task, summary "First", labels {bug}, components {API}. Then: summary twice, a label added and the old one removed,
        // a component added and one removed, the type changed.
        var issue = Map(
            B.Issue(issueType: "Story", summary: "Third", labels: ["feature"], components: ["UI", "DB"]),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Summary("First", "Second")),
            B.History("2", "2026-03-01T10:00:00.000+0000", B.Labels("bug", "bug feature")),
            B.History("3", "2026-03-01T11:00:00.000+0000", B.Labels("bug feature", "feature")),
            B.History("4", "2026-03-01T12:00:00.000+0000", B.ComponentAdded("UI"), B.ComponentRemoved("API")),
            B.History("5", "2026-03-01T13:00:00.000+0000", B.ComponentAdded("DB")),
            B.History("6", "2026-03-01T14:00:00.000+0000", B.IssueType("Task", "Story")),
            B.History("7", "2026-03-01T15:00:00.000+0000", B.Summary("Second", "Third")),
            B.History("8", "2026-03-02T09:00:00.000+0000", B.Status("1", "To Do", "6", "Done")));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reconstructed);
        issue.Snapshot.IssueType.ShouldBe("Task");
        issue.Snapshot.Summary.ShouldBe("First");
        issue.Snapshot.Labels.ShouldBe(["bug"]);
        issue.Snapshot.Components.ShouldBe(["API"]);
    }

    [Fact]
    public void Snapshot_WhenTheHistoryContradictsTheCurrentState_IsInconsistent()
    {
        // The last edit says the summary became "Z", but the issue has "Current".
        var issue = Map(
            B.Issue(summary: "Current"),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Summary("Old", "Z")),
            B.History("2", "2026-03-02T09:00:00.000+0000", B.Status("1", "To Do", "6", "Done")));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Inconsistent);
    }

    [Fact]
    public void Snapshot_ComponentRemovedThatTheIssueStillHas_IsInconsistent()
    {
        // "UI" was removed at some moment and never added again, yet the issue has it now.
        var issue = Map(
            B.Issue(components: ["UI"]),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.ComponentRemoved("UI")));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Inconsistent);
    }

    [Fact]
    public void StatusChain_Broken_MakesTheQualityUnknown_AndKeepsEveryChange()
    {
        // 1 -> 2, then 5 -> 6: the history lacks the step from 2 to 5.
        var issue = Map(
            B.Issue(),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Status("1", "To Do", "2", "In Progress")),
            B.History("2", "2026-03-02T09:00:00.000+0000", B.Status("5", "Blocked", "6", "Done")));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Unknown);
        issue.Changes.Count(change => change.Field == TrackerFields.Status).ShouldBe(2);
    }

    [Fact]
    public void StatusChain_NotEndingAtTheCurrentStatus_IsUnknown()
    {
        var issue = Map(
            B.Issue(statusId: "6", statusName: "Done"),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Status("1", "To Do", "2", "In Progress")));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Unknown);
    }

    [Fact]
    public void UnreadableHistory_IsUnknown()
    {
        var issue = Map(
            B.Issue(),
            new JiraChangeHistory("1", null, B.Text("garbage"), [B.Summary("a", "b")]));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Unknown);
    }

    [Fact]
    public void Description_Edit_ChangesTheSnapshotDescription_ButNeverTheVerdict()
    {
        // The current description is ADF, the old one is wiki markup: they are never compared.
        var issue = Map(
            B.Issue(description: System.Text.Json.Nodes.JsonNode.Parse("""{"type":"doc","version":1,"content":[{"type":"paragraph","content":[{"type":"text","text":"Brand new text"}]}]}""")),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Description("h2. Original\n* point *one*", "something else entirely")));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reconstructed);
        issue.Snapshot.Description.ShouldBe("Original\npoint one");
        issue.DescriptionPlain.ShouldBe("Brand new text");
    }

    [Fact]
    public void Verifier_ComparesTextWithoutRegardToCaseAndPadding()
    {
        var issue = Map(
            B.Issue(summary: "  fix THE export "),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Summary("Old", "Fix the Export")));

        issue.SnapshotQuality.ShouldBe(SnapshotQuality.Reconstructed);
    }

    // ---- The rest of the issue

    [Fact]
    public void InitialValues_AreTheFromOfTheEarliestChange_OtherwiseTheCurrentValue()
    {
        var withHistory = Map(
            B.Issue(statusId: "6", statusName: "Done", extra: System.Text.Json.Nodes.JsonNode.Parse("""{"customfield_10016": 8.0}""")),
            B.History("2", "2026-03-02T09:00:00.000+0000", B.Item("assignee", "assignee", "acc-1", null, "acc-2", null)),
            B.History("1", "2026-03-01T09:00:00.000+0000", B.Status("1", "To Do", "6", "Done")),
            B.History("3", "2026-03-03T09:00:00.000+0000", B.Item("Story point estimate", "customfield_10016", null, "5.0", null, "8.0")));
        var withoutHistory = Map(
            B.Issue(extra: System.Text.Json.Nodes.JsonNode.Parse("""{"customfield_10016": 3}""")));

        withHistory.InitialStatus.ShouldBe(new TrackerStatusRef("1", "To Do"));
        withHistory.InitialAssigneeId.ShouldBe("acc-1");
        withHistory.InitialStoryPoints.ShouldBe(5m);
        withHistory.StoryPoints.ShouldBe(8m);
        withoutHistory.InitialStatus.ShouldBe(new TrackerStatusRef("6", "Done"));
        withoutHistory.InitialAssigneeId.ShouldBeNull("B.Issue has no assignee field");
        withoutHistory.InitialStoryPoints.ShouldBe(3m);
    }

    [Theory]
    [InlineData(90, 2)]
    [InlineData(89, 1)]
    [InlineData(30, 1)]
    [InlineData(29, 0)]
    [InlineData(3600, 60)]
    [InlineData(0, 0)]
    public void Seconds_BecomeMinutes_RoundedHalfAwayFromZero(int seconds, int minutes)
    {
        var issue = Map(B.Issue(extra: System.Text.Json.Nodes.JsonNode.Parse($$"""{"timeoriginalestimate": {{seconds}}, "timespent": {{seconds}}}""")));

        issue.OriginalEstimateMinutes.ShouldBe(minutes);
        issue.TimeSpentMinutes.ShouldBe(minutes);
    }

    [Fact]
    public void MissingEstimate_StaysNull() => Map(B.Issue()).OriginalEstimateMinutes.ShouldBeNull();

    [Theory]
    [InlineData("new", Planner.Domain.Projects.TrackerCategory.ToDo)]
    [InlineData("indeterminate", Planner.Domain.Projects.TrackerCategory.InProgress)]
    [InlineData("done", Planner.Domain.Projects.TrackerCategory.Done)]
    [InlineData("undefined", Planner.Domain.Projects.TrackerCategory.Unknown)]
    [InlineData("something", Planner.Domain.Projects.TrackerCategory.Unknown)]
    public void StatusCategory_IsMappedByItsKey(string key, Planner.Domain.Projects.TrackerCategory expected)
        => Map(B.Issue(statusCategory: key)).CurrentStatusCategory.ShouldBe(expected);

    [Fact]
    public void ParentResolutionAndPriority_AreTaken_WhenPresent_AndNullWhenNot()
    {
        var full = Map(B.Issue(extra: System.Text.Json.Nodes.JsonNode.Parse("""{"parent":{"key":"DEMO-5"},"resolution":{"name":"Done"}}""")));
        var bare = Map(B.Issue(extra: System.Text.Json.Nodes.JsonNode.Parse("""{"parent":null,"resolution":null,"priority":null}""")));

        (full.ParentKey, full.Resolution, full.Priority).ShouldBe(("DEMO-5", "Done", "Medium"));
        (bare.ParentKey, bare.Resolution, bare.Priority).ShouldBe(((string?)null, null, null));
    }

    [Theory]
    [InlineData("""{"id":"1","key":"A-1","fields":{}}""")]
    [InlineData("""{"id":"1","key":"A-1","fields":{"issuetype":{"name":"Task"},"created":"2026-03-01T08:00:00.000+0000"}}""")]
    [InlineData("""{"key":"A-1","fields":{"issuetype":{"name":"Task"}}}""")]
    public void AnIssueWithoutRequiredFields_IsNotMapped(string json)
    {
        var raw = System.Text.Json.JsonSerializer.Deserialize<JiraIssue>(json, WebOptions)!;

        JiraIssueMapper.Map(raw, NormalizedChangelog.Empty, null, new HashSet<string>()).ShouldBeNull();
    }
}
