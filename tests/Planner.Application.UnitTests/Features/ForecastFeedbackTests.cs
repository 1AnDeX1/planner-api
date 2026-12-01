using System.Text.Json;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 10, 10.2: linking a forecast to an issue of the tracker, the actual time ("plan / fact") and taking the link away.</summary>
[Trait("UC", "UC-04")]
public class ForecastFeedbackTests
{
    private static readonly DateTimeOffset Completed = new(2026, 10, 20, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ForecastDto> CreatedAsync(ForecastWorld world, Guid? userId = null)
    {
        var result = await world.Create(userId).HandleAsync(ForecastWorld.NewForecast(world.Project.Id), Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    private static LinkForecastCommand LinkTo(ForecastWorld world, ForecastDto forecast, string? key)
        => new(world.Project.Id, forecast.Id, key);

    private static IssueLinkTarget Usable(int activeMinutes) => new(Guid.NewGuid(), true, false, Completed, Domain.Issues.TargetSource.Worklog, activeMinutes);

    private static string[] FieldCodes(Result<ForecastDto> result, string field)
        => result.Error!.FieldErrors![field];

    // ---- The key ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("DEMO-716", true)]
    [InlineData("  demo-716  ", true)]
    [InlineData("A-1", true)]
    [InlineData("MY_PROJ2-10", true)]
    [InlineData("DEMO716", false)]
    [InlineData("DEMO-", false)]
    [InlineData("DEMO-x", false)]
    [InlineData("-5", false)]
    [InlineData("1DEMO-5", false)]
    [InlineData("DEMO-5-6", false)]
    [InlineData("DE MO-5", false)]
    public async Task Validator_KeyFormat_IsLetterThenLettersDigitsUnderscoresThenDashAndNumber(string key, bool valid)
    {
        var result = await new LinkForecastValidator().ValidateAsync(new LinkForecastCommand(Guid.NewGuid(), Guid.NewGuid(), key), Ct);

        result.IsValid.ShouldBe(valid);
        if (!valid)
        {
            result.Errors.Single().ErrorCode.ShouldBe("invalid_format");
            result.Errors.Single().PropertyName.ShouldBe(nameof(LinkForecastCommand.IssueKey));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Validator_MissingKey_IsRequired(string? key)
    {
        var result = await new LinkForecastValidator().ValidateAsync(new LinkForecastCommand(Guid.NewGuid(), Guid.NewGuid(), key), Ct);

        result.Errors.Single().ErrorCode.ShouldBe("required");
    }

    [Fact]
    public async Task Validator_KeyLongerThanTheLimit_IsInvalid()
    {
        var key = "A" + new string('B', LinkForecastValidator.MaxKeyLength) + "-1";

        var result = await new LinkForecastValidator().ValidateAsync(new LinkForecastCommand(Guid.NewGuid(), Guid.NewGuid(), key), Ct);

        result.Errors.Single().ErrorCode.ShouldBe("invalid_format");
    }

    [Fact]
    public async Task Link_KeyOfAnotherProject_IsWrongProject_AndNothingIsAsked()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);

        var result = await world.Link().HandleAsync(LinkTo(world, forecast, "OTHER-5"), Ct);

        FieldCodes(result, "issueKey").ShouldBe(["wrong_project"]);
        world.World.Adapter.KeysAsked.ShouldBeEmpty();
        world.Predictions.Items.Single().LinkedExternalKey.ShouldBeNull();
    }

    [Fact]
    public async Task Link_PrefixOfTheProjectInAnyCase_IsAccepted_AndTheKeyIsStoredNormalized()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.World.Adapter.IssueByKeyResult = Result.Success<TrackerIssue?>(NewTrackerIssue());

        var result = await world.Link().HandleAsync(LinkTo(world, forecast, "  demo-716 "), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.LinkedExternalKey.ShouldBe("DEMO-716");
        world.World.Adapter.KeysAsked.ShouldBe(["DEMO-716"]);
    }

    // ---- Who may ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Link_ForecastOfSomebodyElse_IsNotFound_ATeamLeadIncluded()
    {
        var world = new ForecastWorld();
        var developer = world.AddMember(ProjectRole.Developer);
        var forecast = await CreatedAsync(world, developer);

        var result = await world.Link(world.TeamLead).HandleAsync(LinkTo(world, forecast, "DEMO-1"), Ct);

        result.Error!.Code.ShouldBe("forecast.not_found");
        world.Predictions.Items.Single().LinkedExternalKey.ShouldBeNull();
        world.World.Adapter.KeysAsked.ShouldBeEmpty();
    }

    [Fact]
    public async Task Link_Stranger_IsProjectNotFound()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);

        var result = await world.Link(Guid.NewGuid()).HandleAsync(LinkTo(world, forecast, "DEMO-1"), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
    }

    [Fact]
    public async Task Unlink_ForecastOfSomebodyElse_IsNotFound()
    {
        var world = new ForecastWorld();
        var developer = world.AddMember(ProjectRole.Developer);
        var forecast = await CreatedAsync(world, developer);
        world.Predictions.Items.Single().LinkTo("DEMO-1", null, world.World.Time.GetUtcNow());

        var result = await world.Unlink(world.TeamLead).HandleAsync(new UnlinkForecastCommand(world.Project.Id, forecast.Id), Ct);

        result.Error!.Code.ShouldBe("forecast.not_found");
        world.Predictions.Items.Single().LinkedExternalKey.ShouldBe("DEMO-1");
    }

    // ---- An issue the history has -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Link_IssueInTheHistory_IsLinkedById_WithoutAskingTheTracker()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var open = new IssueLinkTarget(Guid.NewGuid(), false, false, null, null, null);
        world.Issues.Stored["DEMO-716"] = open;

        var result = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        world.World.Adapter.KeysAsked.ShouldBeEmpty();
        world.World.Adapter.Seen.ShouldBeEmpty();
        var stored = world.Predictions.Items.Single();
        stored.LinkedExternalKey.ShouldBe("DEMO-716");
        stored.LinkedIssueId.ShouldBe(open.Id);
        stored.ActualEffortMinutes.ShouldBeNull();
        result.Value.Actual.ShouldBeNull();
    }

    [Fact]
    public async Task Link_UnusableOrDeletedOrOpenIssue_IsLinked_ButGivesNoFact()
    {
        var world = new ForecastWorld();
        var targets = new[]
        {
            new IssueLinkTarget(Guid.NewGuid(), false, false, Completed, Domain.Issues.TargetSource.Worklog, 300),
            new IssueLinkTarget(Guid.NewGuid(), true, true, Completed, Domain.Issues.TargetSource.Worklog, 300),
            new IssueLinkTarget(Guid.NewGuid(), true, false, null, Domain.Issues.TargetSource.Worklog, 300),
        };

        foreach (var target in targets)
        {
            var forecast = await CreatedAsync(world);
            world.Issues.Stored["DEMO-9"] = target;

            var result = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-9"), Ct);

            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            result.Value.Actual.ShouldBeNull();
            world.Predictions.Items.Single(p => p.Id == forecast.Id).LinkedIssueId.ShouldBe(target.Id);
        }
    }

    [Fact]
    public async Task Link_CompletedUsableIssue_FillsTheFactAtOnce_AndComparesItWithTheForecastAndTheEstimate()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var target = Usable(410);
        world.Issues.Stored["DEMO-716"] = target;

        var result = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct);

        var actual = result.Value.Actual.ShouldNotBeNull();
        actual.EffortMinutes.ShouldBe(410);
        actual.FilledAt.ShouldBe(world.World.Time.GetUtcNow());
        actual.WithinRange.ShouldBe(forecast.P15Minutes <= 410 && 410 <= forecast.P85Minutes);
        actual.ActualToP50!.Value.ShouldBe(410.0 / forecast.P50Minutes!.Value, 1e-12);
        actual.ActualToUserEstimate!.Value.ShouldBe(410.0 / 300.0, 1e-12);
        result.Value.LinkedIssue.ShouldNotBeNull().Key.ShouldBe("DEMO-716");
        result.Value.LinkedIssue!.IssueId.ShouldBe(target.Id);
    }

    [Fact]
    public async Task Link_AfterTheFact_IsAlreadyResolved_AndNothingChanges()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.Issues.Stored["DEMO-716"] = Usable(410);
        (await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct)).IsSuccess.ShouldBeTrue();
        world.World.Audit.Records.Clear();

        var again = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-717"), Ct);

        again.Error!.Code.ShouldBe("forecast.already_resolved");
        again.Error.Type.ShouldBe(ErrorType.Conflict);
        var stored = world.Predictions.Items.Single();
        stored.LinkedExternalKey.ShouldBe("DEMO-716");
        stored.ActualEffortMinutes.ShouldBe(410);
        world.World.Audit.Records.ShouldBeEmpty();
    }

    // ---- An issue only the tracker knows ----------------------------------------------------------------------------------

    [Fact]
    public async Task Link_IssueNotInTheHistory_AsksTheTracker_AndKeepsOnlyTheKey()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.World.Adapter.IssueByKeyResult = Result.Success<TrackerIssue?>(NewTrackerIssue());

        var result = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        world.World.Adapter.KeysAsked.ShouldBe(["DEMO-716"]);
        var stored = world.Predictions.Items.Single();
        stored.LinkedExternalKey.ShouldBe("DEMO-716");
        stored.LinkedIssueId.ShouldBeNull();
        result.Value.LinkedIssue.ShouldBeNull();
        result.Value.Actual.ShouldBeNull();
    }

    [Fact]
    public async Task Link_TrackerKnowsNoSuchIssue_IsNotFound_AndNothingIsSaved()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.World.Adapter.IssueByKeyResult = Result.Success<TrackerIssue?>(null);
        world.World.Audit.Records.Clear();

        var result = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-99999"), Ct);

        FieldCodes(result, "issueKey").ShouldBe(["not_found"]);
        world.Predictions.Items.Single().LinkedExternalKey.ShouldBeNull();
        world.World.Audit.Records.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("tracker.unavailable", ErrorType.ExternalService)]
    [InlineData("tracker.rate_limited", ErrorType.ExternalService)]
    [InlineData("tracker.credentials_rejected", ErrorType.Validation)]
    [InlineData("tracker.not_found", ErrorType.NotFound)]
    public async Task Link_TrackerFails_TheErrorIsReturnedAsIs_AndNothingIsSaved(string code, ErrorType type)
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.World.Adapter.IssueByKeyResult = new Error(code, type);
        world.World.Audit.Records.Clear();

        var result = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct);

        result.Error!.Code.ShouldBe(code);
        result.Error.Type.ShouldBe(type);
        world.Predictions.Items.Single().LinkedExternalKey.ShouldBeNull();
        world.Predictions.Items.Single().LinkedIssueId.ShouldBeNull();
        world.World.Audit.Records.ShouldBeEmpty();
    }

    // ---- Linking again ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Link_Again_ReplacesTheEarlierLink_WhileThereIsNoFact()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var first = new IssueLinkTarget(Guid.NewGuid(), false, false, null, null, null);
        world.Issues.Stored["DEMO-1"] = first;
        (await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-1"), Ct)).IsSuccess.ShouldBeTrue();
        world.World.Adapter.IssueByKeyResult = Result.Success<TrackerIssue?>(NewTrackerIssue());

        var result = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-2"), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        var stored = world.Predictions.Items.Single();
        stored.LinkedExternalKey.ShouldBe("DEMO-2");
        stored.LinkedIssueId.ShouldBeNull();
    }

    [Fact]
    public async Task Link_ConcurrentChange_IsAConcurrentUpdateOfTheForecast()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.Issues.Stored["DEMO-1"] = Usable(100);

        var result = await world.Link(unitOfWork: new ConflictingUnitOfWork()).HandleAsync(LinkTo(world, forecast, "DEMO-1"), Ct);

        result.Error!.Code.ShouldBe("forecast.concurrent_update");
    }

    // ---- The audit log ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Link_Audit_NamesTheKeyAndWhetherTheFactIsIn_AndNeverTheTextOfTheForecast()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.Issues.Stored["DEMO-716"] = Usable(410);
        world.World.Audit.Records.Clear();

        await world.Link().HandleAsync(LinkTo(world, forecast, "demo-716"), Ct);

        var record = world.World.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.PredictionLinked);
        record.ProjectId.ShouldBe(world.Project.Id);
        record.TargetId.ShouldBe(forecast.Id.ToString());
        record.Details!.Keys.Order().ShouldBe(["issueKey", "resolved"]);
        record.Details["issueKey"].ShouldBe("DEMO-716");
        record.Details["resolved"].ShouldBe(true);
        JsonSerializer.Serialize(record).ShouldNotContain("Export reports to Excel");
    }

    [Fact]
    public async Task Link_AuditOfAnOpenIssue_SaysItWasNotResolved()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.Issues.Stored["DEMO-716"] = new IssueLinkTarget(Guid.NewGuid(), false, false, null, null, null);
        world.World.Audit.Records.Clear();

        await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct);

        world.World.Audit.Records.Single().Details!["resolved"].ShouldBe(false);
    }

    // ---- Unlinking --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Unlink_RemovesTheLink_AndRecordsIt()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.Issues.Stored["DEMO-1"] = new IssueLinkTarget(Guid.NewGuid(), false, false, null, null, null);
        await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-1"), Ct);
        world.World.Audit.Records.Clear();

        var result = await world.Unlink().HandleAsync(new UnlinkForecastCommand(world.Project.Id, forecast.Id), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.LinkedExternalKey.ShouldBeNull();
        result.Value.LinkedIssue.ShouldBeNull();
        var record = world.World.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.PredictionUnlinked);
        record.Details!["issueKey"].ShouldBe("DEMO-1");
    }

    [Fact]
    public async Task Unlink_NotLinked_IsOkWithoutAChange_AndWithoutAnAuditRecord()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.World.Audit.Records.Clear();

        var result = await world.Unlink().HandleAsync(new UnlinkForecastCommand(world.Project.Id, forecast.Id), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        JsonSerializer.Serialize(result.Value).ShouldBe(JsonSerializer.Serialize(forecast));
        world.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Unlink_AfterTheFact_IsAlreadyResolved()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.Issues.Stored["DEMO-716"] = Usable(410);
        await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct);

        var result = await world.Unlink().HandleAsync(new UnlinkForecastCommand(world.Project.Id, forecast.Id), Ct);

        result.Error!.Code.ShouldBe("forecast.already_resolved");
        world.Predictions.Items.Single().LinkedExternalKey.ShouldBe("DEMO-716");
    }

    // ---- The forecast as read ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_AfterLinking_ShowsTheSameLinkAndFactAsTheAnswerThatLinked()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.Issues.Stored["DEMO-716"] = Usable(410);
        var linked = await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct);

        var read = await world.Get().HandleAsync(new GetForecastQuery(world.Project.Id, forecast.Id), Ct);

        JsonSerializer.Serialize(read.Value).ShouldBe(JsonSerializer.Serialize(linked.Value));
    }

    [Fact]
    public async Task List_ShowsTheActualTimeAndWhetherItWasInTheRange()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.Issues.Stored["DEMO-716"] = Usable(410);
        await world.Link().HandleAsync(LinkTo(world, forecast, "DEMO-716"), Ct);

        var list = await world.List().HandleAsync(new ListForecastsQuery(world.Project.Id, 1, 20), Ct);

        var item = list.Value.Items.Single();
        item.ActualEffortMinutes.ShouldBe(410);
        item.WithinRange.ShouldBe(forecast.P15Minutes <= 410 && 410 <= forecast.P85Minutes);
        item.LinkedExternalKey.ShouldBe("DEMO-716");
    }

    private static TrackerIssue NewTrackerIssue()
        => new(
            ExternalId: "30001",
            Key: "DEMO-716",
            IssueType: "Task",
            Priority: null,
            ParentKey: null,
            Summary: "A task",
            DescriptionPlain: string.Empty,
            Components: [],
            Labels: [],
            CreatedAt: Completed.AddDays(-5),
            UpdatedAt: Completed,
            Resolution: null,
            OriginalEstimateMinutes: null,
            TimeSpentMinutes: null,
            StoryPoints: null,
            IsDone: false,
            CompletedAt: null,
            CompletionBeforeCreated: false,
            Snapshot: new Domain.Issues.CreationSnapshot("Task", [], [], "A task", string.Empty),
            SnapshotQuality: Domain.Issues.SnapshotQuality.Reliable,
            InitialAssigneeId: null,
            InitialStoryPoints: null,
            BotAccountIds: [],
            Changes: []);
}
