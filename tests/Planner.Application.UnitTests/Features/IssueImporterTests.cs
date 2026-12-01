using System.Reflection;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Features.Sync;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>
/// The import of a small batch (plan 13): the target time (logged time, else the estimate), the completion date from the tracker, the
/// snapshot, the people. There are no statuses, timeline or raw history any more.
/// </summary>
[Trait("UC", "UC-01")]
public class IssueImporterTests
{
    private const string Ann = "acc-1";
    private const string Bob = "acc-2";
    private const string Bot = "bot-automation";

    private static readonly DateTimeOffset Created = new(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Completed = new(2026, 3, 4, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The names of the people are in the change on purpose: a tracker may report them, the importer must not keep them.
    private static TrackerChange Assignee(DateTimeOffset at, string? from, string? to, string? author = null)
        => new(at, "assignee", "assignee", from, from is null ? null : "Ann Smith", to, to is null ? null : "Bob Jones", author);

    private static TrackerChange StoryPoints(DateTimeOffset at, string? from, string? to)
        => new(at, "customfield_10016", "storyPoints", null, from, null, to, null);

    private static TrackerIssue Issue(
        int number,
        int? timeSpent = 90,
        int? estimate = 120,
        bool isDone = true,
        DateTimeOffset? completedAt = null,
        bool completionBeforeCreated = false,
        string? initialAssignee = null,
        IReadOnlyList<TrackerChange>? changes = null,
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
            CreatedAt: Created,
            UpdatedAt: Completed.AddHours(2),
            IsDone: isDone,
            CompletedAt: isDone ? completedAt ?? Completed : completedAt,
            CompletionBeforeCreated: completionBeforeCreated,
            Resolution: resolution,
            OriginalEstimateMinutes: estimate,
            TimeSpentMinutes: timeSpent,
            StoryPoints: storyPoints,
            Snapshot: new CreationSnapshot("Story", ["Export"], ["csv"], "Export report to CSV", "Large files fail"),
            SnapshotQuality: SnapshotQuality.Reliable,
            InitialAssigneeId: initialAssignee,
            InitialStoryPoints: initialStoryPoints,
            BotAccountIds: [Bot],
            Changes: changes ?? []);

    private sealed class Harness
    {
        public Harness()
        {
            World = new TrackerWorld();
            Project = World.AddProject(World.AddConnection());
            Importer = new IssueImporter(World.UnitOfWork, Issues, People);
            Context = new ImportContext(World.Adapter, new ConnectionInfo(TrackerType.Jira, TrackerWorld.JiraUrl, null, new NoCredentials()));
        }

        public TrackerWorld World { get; }

        public Project Project { get; }

        public InMemoryIssueRepository Issues { get; } = new();

        public InMemoryTrackerPersonRepository People { get; } = new();

        public IssueImporter Importer { get; }

        public ImportContext Context { get; }

        public async Task<int> ImportAsync(params TrackerIssue[] issues)
        {
            var result = await Importer.ImportBatchAsync(Project, Context, issues, World.Time.GetUtcNow(), Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            return result.Value;
        }

        public Planner.Domain.Issues.Issue Stored(string key) => Issues.Items.Single(issue => issue.ExternalKey == key);

        public TrackerPerson Person(string accountId) => People.Items.Single(person => person.ExternalAccountId == accountId);
    }

    // ---- the target time ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_TheTargetIsTheWorklog_ThenTheEstimate_ThenNone()
    {
        var harness = new Harness();

        var written = await harness.ImportAsync(
            Issue(1),
            Issue(2, timeSpent: null),
            Issue(3, timeSpent: null, estimate: null),
            Issue(4, timeSpent: 0, estimate: 45));

        written.ShouldBe(4);

        var withWorklog = harness.Stored("DEMO-1");
        withWorklog.ProjectId.ShouldBe(harness.Project.Id);
        withWorklog.TargetMinutes.ShouldBe(90);
        withWorklog.TargetSource.ShouldBe(TargetSource.Worklog);
        withWorklog.IsEligible.ShouldBeTrue();
        withWorklog.CompletedAt.ShouldBe(Completed);
        withWorklog.Url.ShouldBe($"{TrackerWorld.JiraUrl}/browse/DEMO-1");
        withWorklog.Features!.Tokens.ShouldBe(["export", "report", "csv", "large", "files", "fail"]);

        var estimateOnly = harness.Stored("DEMO-2");
        (estimateOnly.TargetMinutes, estimateOnly.TargetSource).ShouldBe((120, TargetSource.Estimate));
        estimateOnly.IsEligible.ShouldBeTrue();

        var nothing = harness.Stored("DEMO-3");
        (nothing.TargetMinutes, nothing.TargetSource).ShouldBe((null, null));
        nothing.IneligibleReason.ShouldBe(IneligibleReason.NoTarget);

        harness.Stored("DEMO-4").TargetSource.ShouldBe(TargetSource.Estimate);
    }

    [Fact]
    public async Task ImportBatch_ALaterWorklog_MovesTheTargetFromTheEstimateToIt()
    {
        var harness = new Harness();
        await harness.ImportAsync(Issue(1, timeSpent: null));
        harness.Stored("DEMO-1").TargetSource.ShouldBe(TargetSource.Estimate);

        await harness.ImportAsync(Issue(1, timeSpent: 300));

        harness.Issues.Items.Count.ShouldBe(1);
        harness.Stored("DEMO-1").TargetMinutes.ShouldBe(300);
        harness.Stored("DEMO-1").TargetSource.ShouldBe(TargetSource.Worklog);
    }

    // ---- the completion date comes from the tracker ----------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_DoneWithoutADate_IsNoCompletedAt()
    {
        var harness = new Harness();
        var noDate = Issue(1) with { CompletedAt = null };

        await harness.ImportAsync(noDate);

        var stored = harness.Stored("DEMO-1");
        stored.IsDone.ShouldBeTrue();
        stored.CompletedAt.ShouldBeNull();
        stored.IneligibleReason.ShouldBe(IneligibleReason.NoCompletedAt);
        stored.CompletionBeforeCreated.ShouldBeFalse();
    }

    [Fact]
    public async Task ImportBatch_ADateEarlierThanTheCreation_IsNotUsed_AndIsFlagged()
    {
        var harness = new Harness();

        await harness.ImportAsync(Issue(1, isDone: true, completedAt: Created.AddDays(-3)));
        await harness.ImportAsync(Issue(2) with { CompletedAt = null, CompletionBeforeCreated = true });

        foreach (var key in new[] { "DEMO-1", "DEMO-2" })
        {
            var stored = harness.Stored(key);
            stored.CompletedAt.ShouldBeNull();
            stored.CompletionBeforeCreated.ShouldBeTrue();
            stored.IneligibleReason.ShouldBe(IneligibleReason.NoCompletedAt);
        }
    }

    [Fact]
    public async Task ImportBatch_AReopenedIssue_BecomesNotCompleted()
    {
        var harness = new Harness();
        await harness.ImportAsync(Issue(1));
        harness.Stored("DEMO-1").IsEligible.ShouldBeTrue();

        await harness.ImportAsync(Issue(1, isDone: false, resolution: null));

        var stored = harness.Stored("DEMO-1");
        stored.IsDone.ShouldBeFalse();
        stored.CompletedAt.ShouldBeNull();
        stored.IsEligible.ShouldBeFalse();
        stored.IneligibleReason.ShouldBe(IneligibleReason.NotCompleted);
    }

    // ---- people --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_CreatesThePeopleOfTheAssigneeHistory_AndFlagsTheBots()
    {
        var harness = new Harness();
        var issue = Issue(1, changes: [Assignee(Completed.AddDays(-2), null, Ann), Assignee(Completed.AddDays(-1), Ann, Bob)]);

        await harness.ImportAsync(issue);

        harness.People.Items.Select(person => person.ExternalAccountId).Order().ShouldBe([Ann, Bob, Bot]);
        harness.People.Items.ShouldAllBe(person => person.ConnectionId == harness.Project.ConnectionId);
        harness.Person(Bot).IsBot.ShouldBeTrue();
        harness.Person(Ann).IsBot.ShouldBeFalse();
    }

    [Fact]
    public async Task ImportBatch_ThePrimaryPersonIsTheAssigneeAtCompletion()
    {
        var harness = new Harness();
        var reassigned = Issue(1, changes: [Assignee(Completed.AddDays(-2), null, Ann), Assignee(Completed.AddDays(-1), Ann, Bob)]);
        var afterwards = Issue(2, changes: [Assignee(Completed.AddDays(-2), null, Ann), Assignee(Completed.AddDays(1), Ann, Bob)]);

        await harness.ImportAsync(reassigned, afterwards);

        harness.Stored("DEMO-1").PrimaryPersonId.ShouldBe(harness.Person(Bob).Id);
        harness.Stored("DEMO-2").PrimaryPersonId.ShouldBe(harness.Person(Ann).Id);
    }

    [Fact]
    public async Task ImportBatch_ABotIsNeverThePrimaryPerson()
    {
        var harness = new Harness();

        await harness.ImportAsync(Issue(1, initialAssignee: Bot));

        harness.Stored("DEMO-1").PrimaryPersonId.ShouldBeNull();
    }

    [Fact]
    public async Task ImportBatch_ANotCompletedIssue_HasNoPrimaryPerson()
    {
        var harness = new Harness();

        await harness.ImportAsync(Issue(1, isDone: false, initialAssignee: Ann));

        harness.Stored("DEMO-1").PrimaryPersonId.ShouldBeNull();
    }

    // ---- story points and complexity -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_TakesTheStoryPointsTheIssueHadAtCreation_NotTheCurrentOnes()
    {
        var harness = new Harness();
        var issue = Issue(
            1,
            changes: [StoryPoints(Created.AddDays(1), "3", "5"), StoryPoints(Created.AddDays(2), "5", "8")],
            initialStoryPoints: 3m,
            storyPoints: 8m);

        await harness.ImportAsync(issue);

        var stored = harness.Stored("DEMO-1");
        stored.StoryPoints.ShouldBe(8m);
        stored.Features!.StoryPoints.ShouldBe(3m);
        stored.Features.StoryPointsOrigin.ShouldBe(StoryPointsOrigin.Creation);
    }

    [Fact]
    public async Task ImportBatch_NothingAtCreation_TakesTheFirstValueEverSet_AndSaysSo()
    {
        var harness = new Harness();
        var issue = Issue(
            1,
            changes: [StoryPoints(Created.AddDays(1), null, "5"), StoryPoints(Created.AddDays(2), "5", "8")],
            initialStoryPoints: null,
            storyPoints: 8m);

        await harness.ImportAsync(issue);

        harness.Stored("DEMO-1").Features!.StoryPoints.ShouldBe(5m);
        harness.Stored("DEMO-1").Features!.StoryPointsOrigin.ShouldBe(StoryPointsOrigin.FirstSet);
    }

    [Fact]
    public async Task ImportBatch_NeverSet_HasNoStoryPoints()
    {
        var harness = new Harness();

        await harness.ImportAsync(Issue(1, initialStoryPoints: null, storyPoints: null));

        harness.Stored("DEMO-1").Features!.StoryPoints.ShouldBeNull();
        harness.Stored("DEMO-1").Features!.StoryPointsOrigin.ShouldBe(StoryPointsOrigin.None);
    }

    [Fact]
    public async Task ImportBatch_UsesTheComplexityMappingOfTheProject()
    {
        var harness = new Harness();
        harness.Project.ChangeComplexityMapping(
            ComplexityMapping.Create(ComplexitySource.Manual, harness.World.Time.GetUtcNow(), [new ComplexityRule(0, 99999.99m, 7)]),
            harness.World.Time.GetUtcNow());

        await harness.ImportAsync(Issue(1));

        var features = harness.Stored("DEMO-1").Features!;
        features.Complexity.ShouldBe(7);
        features.ComplexityMappingVersion.ShouldBe(harness.Project.ComplexityMappingVersion);
    }

    // ---- upsert and privacy --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ImportBatch_TheSameIssueAgain_UpdatesItInsteadOfAddingAnother()
    {
        var harness = new Harness();
        await harness.ImportAsync(Issue(1));
        var id = harness.Stored("DEMO-1").Id;

        await harness.ImportAsync(Issue(1) with { Summary = "Export report to CSV, renamed" });

        harness.Issues.Items.Count.ShouldBe(1);
        harness.Stored("DEMO-1").Id.ShouldBe(id);
        harness.Stored("DEMO-1").Summary.ShouldBe("Export report to CSV, renamed");
    }

    [Fact]
    public async Task ImportBatch_DoesNotChangeTheVersionsOfTheProject()
    {
        var harness = new Harness();
        var versions = (harness.Project.ComplexityMappingVersion, harness.Project.IndexVersion);

        await harness.ImportAsync(Issue(1), Issue(2, timeSpent: null));

        (harness.Project.ComplexityMappingVersion, harness.Project.IndexVersion).ShouldBe(versions);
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
    public void TrackerIssue_HasExactlyTwoFieldsAboutTime_AndNothingByAuthorOfAWorklog()
    {
        // Privacy (ADR 0014): of the time only the total logged and the estimate come from the tracker; no record of a worklog, no author.
        var names = typeof(TrackerIssue).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(property => property.Name).ToArray();

        names.Where(name => name.Contains("TimeSpent", StringComparison.Ordinal) || name.Contains("Estimate", StringComparison.Ordinal) || name.Contains("Worklog", StringComparison.OrdinalIgnoreCase))
            .Order()
            .ShouldBe(["OriginalEstimateMinutes", "TimeSpentMinutes"]);
        typeof(TrackerIssue).GetProperties().Select(property => property.PropertyType.Name).ShouldNotContain(name => name.Contains("Worklog", StringComparison.OrdinalIgnoreCase));
    }
}
