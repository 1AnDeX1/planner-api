using System.Text.Json;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Features.Issues;
using Planner.Application.Features.Sync;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>The import of a small batch (docs: plans/06, 6.3): statuses, people, timeline, snapshot, active time, raw history.</summary>
public class IssueImporterTests
{
    private const string Ann = "acc-1";
    private const string Bob = "acc-2";
    private const string Bot = "bot-automation";

    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TrackerStatusRef ToDo = new("1", "To Do");
    private static readonly TrackerStatusRef InProgress = new("2", "In Progress");
    private static readonly TrackerStatusRef CodeReview = new("3", "Code Review");
    private static readonly TrackerStatusRef Done = new("6", "Done");
    private static readonly TrackerStatusRef InTesting = new("7", "In Testing");

    /// <summary>A local time in Kyiv on a working day: 2026-03-02 is a Monday and Kyiv is on UTC+2 until the end of March.</summary>
    private static DateTimeOffset Mon(int hour, int minute = 0)
    {
        var local = new DateTime(2026, 3, 2, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local));
    }

    private static TrackerChange Status(DateTimeOffset at, TrackerStatusRef from, TrackerStatusRef to, string? author = null)
        => new(at, "status", "status", from.ExternalId, from.Name, to.ExternalId, to.Name, author);

    // The names of the people are in the change on purpose: a tracker may report them, the importer must not keep them.
    private static TrackerChange Assignee(DateTimeOffset at, string? from, string? to, string? author = null)
        => new(at, "assignee", "assignee", from, from is null ? null : "Ann Smith", to, to is null ? null : "Bob Jones", author);

    private static TrackerChange StoryPoints(DateTimeOffset at, string? from, string? to)
        => new(at, "customfield_10016", "storyPoints", null, from, null, to, null);

    private static TrackerIssue Issue(
        int number,
        TrackerStatusRef current,
        TrackerCategory category,
        TrackerStatusRef initial,
        string? initialAssignee,
        IReadOnlyList<TrackerChange> changes,
        decimal? initialStoryPoints = 3m,
        decimal? storyPoints = 3m,
        string? resolution = "Done")
        => new(
            ExternalId: (10000 + number).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Key: $"DEMO-{number}",
            IssueType: "Story",
            Priority: "High",
            ParentKey: null,
            Summary: "Export report to CSV",
            DescriptionPlain: "Large files fail",
            Components: ["Export"],
            Labels: ["csv"],
            CreatedAt: Mon(9),
            UpdatedAt: Mon(18),
            Resolution: resolution,
            OriginalEstimateMinutes: 120,
            TimeSpentMinutes: null,
            StoryPoints: storyPoints,
            CurrentStatus: current,
            CurrentStatusCategory: category,
            Snapshot: new CreationSnapshot("Story", ["Export"], ["csv"], "Export report to CSV", "Large files fail"),
            SnapshotQuality: SnapshotQuality.Reliable,
            InitialStatus: initial,
            InitialAssigneeId: initialAssignee,
            InitialStoryPoints: initialStoryPoints,
            BotAccountIds: [Bot],
            Changes: changes);

    /// <summary>To Do, then In Progress by Ann from 10:00, Code Review from 14:00 (waiting), Done at 16:00: 240 working minutes.</summary>
    private static TrackerIssue Normal(int number = 1) => Issue(
        number,
        Done,
        TrackerCategory.Done,
        ToDo,
        null,
        [
            Status(Mon(10), ToDo, InProgress),
            Assignee(Mon(10), null, Ann),
            Status(Mon(14), InProgress, CodeReview, author: Bot),
            Status(Mon(16), CodeReview, Done),
        ]);

    /// <summary>
    /// Passes through "In Testing", a status the project does not list. Bob works 30 minutes, then the bot holds the issue for
    /// 90 minutes: the bot has the longest time in work, and still must not be the primary person.
    /// </summary>
    private static TrackerIssue WithBot(int number = 2) => Issue(
        number,
        Done,
        TrackerCategory.Done,
        ToDo,
        null,
        [
            Status(Mon(10), ToDo, InProgress),
            Assignee(Mon(10), null, Bob),
            Assignee(Mon(10, 30), Bob, Bot),
            Status(Mon(12), InProgress, InTesting),
            Status(Mon(13), InTesting, Done),
        ]);

    /// <summary>Never in work: from To Do straight to Done.</summary>
    private static TrackerIssue NoWork(int number = 3) => Issue(
        number,
        Done,
        TrackerCategory.Done,
        ToDo,
        null,
        [Status(Mon(12), ToDo, Done)]);

    private sealed class Harness
    {
        public Harness(bool storeRawHistory = true)
        {
            World = new TrackerWorld();
            Project = World.AddProject(World.AddConnection());
            var settings = new SyncOptions { StoreRawHistory = storeRawHistory };
            Importer = new IssueImporter(World.UnitOfWork, Issues, People, RawHistory, Options.Create(settings));
            Context = new ImportContext(World.Adapter, new ConnectionInfo(TrackerType.Jira, TrackerWorld.JiraUrl, null, new NoCredentials()));
        }

        public TrackerWorld World { get; }

        public Project Project { get; }

        public InMemoryIssueRepository Issues { get; } = new();

        public InMemoryTrackerPersonRepository People { get; } = new();

        public InMemoryRawHistoryStore RawHistory { get; } = new();

        public IssueImporter Importer { get; }

        public ImportContext Context { get; }

        public async Task<int> ImportAsync(params TrackerIssue[] issues)
        {
            var result = await Importer.ImportBatchAsync(Project, Context, issues, World.Time.GetUtcNow(), Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            return result.Value;
        }

        public Issue Stored(string key) => Issues.Items.Single(issue => issue.ExternalKey == key);

        public TrackerPerson Person(string accountId) => People.Items.Single(person => person.ExternalAccountId == accountId);
    }

    // ---- what is written ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_WritesEveryIssueWithItsDerivedValues()
    {
        var harness = new Harness();

        var written = await harness.ImportAsync(Normal(), WithBot(), NoWork());

        written.ShouldBe(3);
        harness.Issues.Items.Count.ShouldBe(3);

        var normal = harness.Stored("DEMO-1");
        normal.ProjectId.ShouldBe(harness.Project.Id);
        normal.ActiveMinutes.ShouldBe(240);
        normal.Episodes.ShouldBe(1);
        normal.IsEligible.ShouldBeTrue();
        normal.CompletedAt.ShouldBe(Mon(16));
        normal.ActiveTimeMappingVersion.ShouldBe(harness.Project.MappingVersion);
        normal.Url.ShouldBe($"{TrackerWorld.JiraUrl}/browse/DEMO-1");
        normal.FinalStatusId.ShouldBe(harness.Project.Statuses.Single(status => status.ExternalStatusId == "6").Id);
        normal.Features!.Tokens.ShouldBe(["export", "report", "csv", "large", "files", "fail"]);

        var bot = harness.Stored("DEMO-2");
        bot.ActiveMinutes.ShouldBe(120);
        bot.IsEligible.ShouldBeTrue();

        var noWork = harness.Stored("DEMO-3");
        noWork.IsEligible.ShouldBeFalse();
        noWork.IneligibleReason.ShouldBe(IneligibleReason.NoInWorkTime);
    }

    [Fact]
    public async Task ImportBatch_BuildsTheTimelineFromTheStatusAndAssigneeChanges()
    {
        var harness = new Harness();

        await harness.ImportAsync(Normal());

        var intervals = harness.Stored("DEMO-1").Intervals;
        intervals.Select(interval => (interval.StartAt, interval.EndAt)).ShouldBe(
        [
            (Mon(9), Mon(10)),
            (Mon(10), Mon(14)),
            (Mon(14), Mon(16)),
            (Mon(16), (DateTimeOffset?)null),
        ]);
        intervals[1].PersonId.ShouldBe(harness.Person(Ann).Id);
    }

    [Fact]
    public async Task ImportBatch_RegistersTheStatusesMetInTheHistory()
    {
        var harness = new Harness();
        harness.Project.Statuses.Count.ShouldBe(6);

        await harness.ImportAsync(WithBot());

        harness.Project.Statuses.Count.ShouldBe(7);
        var inTesting = harness.Project.Statuses.Single(status => status.ExternalStatusId == "7");
        inTesting.Name.ShouldBe("In Testing");
        inTesting.InWorkflow.ShouldBeFalse();
        inTesting.TrackerCategory.ShouldBe(TrackerCategory.Unknown);
        inTesting.Role.ShouldBe(StatusRole.NotCounted);
        inTesting.RoleSource.ShouldBe(RoleSource.Auto);

        // The statuses the project already had keep their role, their source and their place in the workflow.
        var inProgress = harness.Project.Statuses.Single(status => status.ExternalStatusId == "2");
        inProgress.InWorkflow.ShouldBeTrue();
        inProgress.Role.ShouldBe(StatusRole.InWork);
    }

    [Fact]
    public async Task ImportBatch_DoesNotChangeTheVersionsOfTheProject()
    {
        var harness = new Harness();
        var versions = (harness.Project.MappingVersion, harness.Project.ComplexityMappingVersion, harness.Project.IndexVersion);

        await harness.ImportAsync(Normal(), WithBot());

        (harness.Project.MappingVersion, harness.Project.ComplexityMappingVersion, harness.Project.IndexVersion).ShouldBe(versions);
    }

    [Fact]
    public async Task ImportBatch_KnowsTheCategoryOfAHistoricalStatusThatIsCurrentForAnotherIssue()
    {
        var harness = new Harness();
        var stuckInTesting = Issue(4, InTesting, TrackerCategory.InProgress, ToDo, null, [Status(Mon(10), ToDo, InTesting)], resolution: null);

        await harness.ImportAsync(WithBot(), stuckInTesting);

        var status = harness.Project.Statuses.Single(status => status.ExternalStatusId == "7");
        status.TrackerCategory.ShouldBe(TrackerCategory.InProgress);

        // The suggestion is made with the category that is known, so "In Testing" (an in-progress status whose name says "test") waits.
        status.Role.ShouldBe(StatusRole.Waiting);
        status.RoleSource.ShouldBe(RoleSource.Auto);
    }

    // ---- people --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_CreatesThePeopleOfTheHistory_AndFlagsTheBots()
    {
        var harness = new Harness();

        await harness.ImportAsync(Normal(), WithBot());

        harness.People.Items.Select(person => person.ExternalAccountId).Order().ShouldBe([Ann, Bob, Bot]);
        harness.People.Items.ShouldAllBe(person => person.ConnectionId == harness.Project.ConnectionId);
        harness.Person(Bot).IsBot.ShouldBeTrue();
        harness.Person(Ann).IsBot.ShouldBeFalse();
        harness.Person(Bob).IsBot.ShouldBeFalse();
    }

    [Fact]
    public async Task ImportBatch_NeverMakesABotThePrimaryPerson()
    {
        var harness = new Harness();

        await harness.ImportAsync(WithBot());

        // The bot held the issue in work for 90 minutes, Bob for 30: Bob is the primary person all the same.
        harness.Stored("DEMO-2").PrimaryPersonId.ShouldBe(harness.Person(Bob).Id);
    }

    [Fact]
    public async Task ImportBatch_TheOnlyAssigneeIsABot_LeavesNoPrimaryPerson()
    {
        var harness = new Harness();
        var botOnly = Issue(5, Done, TrackerCategory.Done, ToDo, Bot, [Status(Mon(10), ToDo, InProgress), Status(Mon(12), InProgress, Done)]);

        await harness.ImportAsync(botOnly);

        harness.Stored("DEMO-5").PrimaryPersonId.ShouldBeNull();
    }

    [Fact]
    public async Task ImportBatch_TheInitialAssigneeHoldsTheFirstInterval()
    {
        var harness = new Harness();
        var assigned = Issue(6, Done, TrackerCategory.Done, ToDo, Ann, [Status(Mon(10), ToDo, InProgress), Status(Mon(12), InProgress, Done)]);

        await harness.ImportAsync(assigned);

        harness.Stored("DEMO-6").Intervals.ShouldAllBe(interval => interval.PersonId == harness.Person(Ann).Id);
        harness.Stored("DEMO-6").PrimaryPersonId.ShouldBe(harness.Person(Ann).Id);
    }

    // ---- raw history ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_KeepsACleanRawHistory_WithoutNamesOrTrackerAccountIds()
    {
        var harness = new Harness();

        await harness.ImportAsync(Normal(), WithBot());

        harness.RawHistory.Items.Count.ShouldBe(2);
        var stored = harness.RawHistory.Items[harness.Stored("DEMO-2").Id];
        stored.SourceVersion.ShouldBe("jira-1");

        // Neither the names that the tracker reported nor the tracker's own account ids are in the payload...
        stored.PayloadJson.ShouldNotContain("Ann Smith");
        stored.PayloadJson.ShouldNotContain("Bob Jones");
        stored.PayloadJson.ShouldNotContain(Bob);
        stored.PayloadJson.ShouldNotContain(Bot);

        // ...only the ids of the people of the system.
        var changes = RawHistorySerializer.Deserialize(stored.PayloadJson);
        changes.Count.ShouldBe(5);
        var toBot = changes.Single(change => change.Field == "assignee" && change.ToId == harness.Person(Bot).Id.ToString());
        toBot.FromId.ShouldBe(harness.Person(Bob).Id.ToString());
        toBot.From.ShouldBeNull();
        toBot.To.ShouldBeNull();
        changes.Where(change => change.Field == "status").ShouldAllBe(change => change.FromId != null && change.From != null);
    }

    [Fact]
    public async Task ImportBatch_TheAuthorOfAChangeIsThePersonId()
    {
        var harness = new Harness();

        await harness.ImportAsync(Normal());

        var changes = RawHistorySerializer.Deserialize(harness.RawHistory.Items.Values.Single().PayloadJson);
        changes.Single(change => change.AuthorPersonId is not null).AuthorPersonId.ShouldBe(harness.Person(Bot).Id);
        changes.Count(change => change.AuthorPersonId is null).ShouldBe(changes.Count - 1);
    }

    [Fact]
    public async Task ImportBatch_FlushesBeforeWritingTheRawHistory()
    {
        var harness = new Harness();

        await harness.ImportAsync(Normal());

        harness.World.UnitOfWork.Flushes.ShouldBe(1);
    }

    [Fact]
    public async Task ImportBatch_WithRawHistoryOff_KeepsNone()
    {
        var harness = new Harness(storeRawHistory: false);

        await harness.ImportAsync(Normal());

        harness.RawHistory.Items.ShouldBeEmpty();
        harness.World.UnitOfWork.Flushes.ShouldBe(0);
    }

    // ---- story points and complexity -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_TakesTheStoryPointsTheIssueHadWhenWorkBegan()
    {
        var harness = new Harness();
        // 3 points at creation, raised to 5 at the moment work starts, 8 after the work was done.
        var issue = Issue(
            7,
            Done,
            TrackerCategory.Done,
            ToDo,
            null,
            [
                Status(Mon(10), ToDo, InProgress),
                StoryPoints(Mon(10), "3", "5"),
                Status(Mon(12), InProgress, Done),
                StoryPoints(Mon(15), "5", "8"),
            ],
            initialStoryPoints: 3m,
            storyPoints: 8m);

        await harness.ImportAsync(issue);

        var stored = harness.Stored("DEMO-7");
        stored.StoryPoints.ShouldBe(8m);
        stored.Features!.StoryPoints.ShouldBe(5m);
    }

    [Fact]
    public async Task ImportBatch_UsesTheComplexityMappingOfTheProject()
    {
        var harness = new Harness();
        harness.Project.ChangeComplexityMapping(
            ComplexityMapping.Create(ComplexitySource.Manual, harness.World.Time.GetUtcNow(), [new ComplexityRule(0, 99999.99m, 7)]),
            harness.World.Time.GetUtcNow());

        await harness.ImportAsync(Normal());

        var features = harness.Stored("DEMO-1").Features!;
        features.Complexity.ShouldBe(7);
        features.ComplexityMappingVersion.ShouldBe(harness.Project.ComplexityMappingVersion);
    }

    // ---- upsert --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_TheSameIssueAgain_UpdatesItInsteadOfAddingAnother()
    {
        var harness = new Harness();
        await harness.ImportAsync(Normal());
        var id = harness.Stored("DEMO-1").Id;

        await harness.ImportAsync(Normal() with { Summary = "Export report to CSV, renamed" });

        harness.Issues.Items.Count.ShouldBe(1);
        harness.Stored("DEMO-1").Id.ShouldBe(id);
        harness.Stored("DEMO-1").Summary.ShouldBe("Export report to CSV, renamed");
        harness.Stored("DEMO-1").Intervals.Count.ShouldBe(4);
        harness.RawHistory.Items.Count.ShouldBe(1);
        harness.People.Items.Count.ShouldBe(2);
    }

    [Fact]
    public async Task ImportBatch_AReopenedIssue_BecomesNotCompleted()
    {
        var harness = new Harness();
        await harness.ImportAsync(Normal());
        harness.Stored("DEMO-1").IsEligible.ShouldBeTrue();

        // The same issue, reopened: it ends in In Progress now.
        var reopened = Normal() with
        {
            CurrentStatus = InProgress,
            CurrentStatusCategory = TrackerCategory.InProgress,
            Resolution = null,
            Changes = [.. Normal().Changes, Status(Mon(17), Done, InProgress)],
        };
        await harness.ImportAsync(reopened);

        var stored = harness.Stored("DEMO-1");
        stored.CompletedAt.ShouldBeNull();
        stored.IsEligible.ShouldBeFalse();
        stored.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
    }

    [Fact]
    public async Task ImportBatch_AnEmptyBatch_WritesNothing()
    {
        var harness = new Harness();

        (await harness.ImportAsync()).ShouldBe(0);

        harness.Issues.Items.ShouldBeEmpty();
        harness.People.Items.ShouldBeEmpty();
    }

    [Fact]
    public void RawHistory_IsAnArrayOfCamelCaseObjects()
    {
        var json = RawHistorySerializer.Serialize([new RawChange(Mon(10), "status", "status", "1", "To Do", "2", "In Progress", null)]);

        using var document = JsonDocument.Parse(json);
        document.RootElement.ValueKind.ShouldBe(JsonValueKind.Array);
        document.RootElement[0].EnumerateObject().Select(property => property.Name)
            .ShouldBe(["at", "fieldId", "field", "fromId", "from", "toId", "to", "authorPersonId"]);
    }
}
