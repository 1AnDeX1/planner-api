using System.Text.Json;
using Microsoft.Extensions.Logging;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.Features.Forecasts;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Integrations;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 15 (UC-10): creating an issue in the tracker from a forecast, and what leaves Planner when it is done.</summary>
[Trait("UC", "UC-10")]
public class CreateTrackerIssueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Setting
    {
        public Setting(int historySize = 30, bool allow = true, bool capable = true)
        {
            World = new ForecastWorld(historySize);
            Connection = World.World.Connections.Items.Single();
            Connection.SetIssueCreation(allow, World.World.Time.GetUtcNow());
            World.World.Adapter.Capabilities = new TrackerCapabilities(true, true, false, false, 100, CanCreateIssues: capable);
        }

        public ForecastWorld World { get; }

        public TrackerConnection Connection { get; }

        public SpyIssueCreator Creator { get; } = new();

        public ForecastIssueGate Gate { get; } = new();

        public ListLogger<CreateTrackerIssueHandler> Log { get; } = new();

        public Prediction Stored => World.Predictions.Items.Single();

        public IReadOnlyList<AuditRecordView> Audit
            => [.. World.World.Audit.Records.Select(record => new AuditRecordView(record.Action, record.ProjectId, record.TargetId, record.Details))];

        public CreateTrackerIssueHandler Handler(
            Guid? userId = null, IUnitOfWork? unitOfWork = null, ITrackerIssueCreatorFactory? creators = null, IConnectionInfoFactory? infos = null)
            => new(
                new FakeProjectAccess(new FakeCurrentUser(userId ?? World.TeamLead), World.World.Projects),
                World.World.ProjectQueries,
                World.Predictions,
                World.Issues,
                World.World.Connections,
                World.World.Adapters,
                creators ?? new FakeIssueCreatorFactory(Creator),
                infos ?? World.World.Infos,
                Gate,
                World.Mapper,
                World.World.Audit,
                unitOfWork ?? World.World.UnitOfWork,
                World.World.Time,
                Log);

        public async Task<ForecastDto> ForecastAsync(Guid? userId = null, CreateForecastCommand? command = null)
        {
            var result = await World.Create(userId).HandleAsync(command ?? ForecastWorld.NewForecast(World.Project.Id), Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            World.World.Audit.Records.Clear();
            return result.Value;
        }

        public CreateTrackerIssueCommand Command(
            ForecastDto forecast, string? summary = null, string? description = null, string? type = null, bool estimate = false, bool range = false)
            => new(World.Project.Id, forecast.Id, summary, description, type, estimate, range);

        public void ShouldBeUntouched()
        {
            Creator.Requests.ShouldBeEmpty();
            Stored.LinkedExternalKey.ShouldBeNull();
            World.World.Audit.Records.ShouldBeEmpty();
        }
    }

    private sealed record AuditRecordView(string Action, Guid? ProjectId, string? TargetId, IReadOnlyDictionary<string, object?>? Details);

    // ---- Success ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_SendsWhatTheFormHad_LinksAsCreated_AndRecordsTheKeyOnly()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        var result = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Key.ShouldBe("DEMO-901");
        result.Value.Url.ShouldBe("https://acme.atlassian.net/browse/DEMO-901");
        result.Value.EstimateSkipped.ShouldBeFalse();
        result.Value.Forecast.LinkedExternalKey.ShouldBe("DEMO-901");
        result.Value.Forecast.LinkedSource.ShouldBe(LinkSource.Created);
        result.Value.Forecast.ActualStatus.ShouldBe(ActualStatus.Pending);

        var request = setting.Creator.Requests.ShouldHaveSingleItem();
        request.ProjectKey.ShouldBe("DEMO");
        request.Summary.ShouldBe("Export reports to Excel for large projects");
        request.Description.ShouldBe("Reports time out");
        request.IssueTypeName.ShouldBe("story");
        request.Components.ShouldBe(["export"]);
        request.Labels.ShouldBe(["excel"]);
        request.OriginalEstimateMinutes.ShouldBeNull();

        setting.Stored.LinkedSource.ShouldBe(LinkSource.Created);
        var record = setting.Audit.ShouldHaveSingleItem();
        record.Action.ShouldBe(AuditActions.ForecastIssueCreated);
        record.ProjectId.ShouldBe(setting.World.Project.Id);
        record.TargetId.ShouldBe(forecast.Id.ToString());
        record.Details!.Keys.ShouldBe(["issueKey"]);
        record.Details["issueKey"].ShouldBe("DEMO-901");
        setting.Gate.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Create_WithoutTheFlags_NothingOfTheEstimateOrTheRangeLeaves()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        forecast.Input.UserEstimateMinutes.ShouldBe(300);

        await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        var request = setting.Creator.Requests.Single();
        request.OriginalEstimateMinutes.ShouldBeNull();
        request.Description.ShouldBe("Reports time out");
        var sent = JsonSerializer.Serialize(request);
        sent.ShouldNotContain("Planner");
        sent.ShouldNotContain("P15");
        sent.ShouldNotContain("300");
    }

    [Fact]
    public async Task Create_WithTheFlags_SendsTheEstimate_AndOneLineAboutTheRangeAtTheEnd()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        var result = await setting.Handler().HandleAsync(setting.Command(forecast, estimate: true, range: true), Ct);

        var request = setting.Creator.Requests.Single();
        request.OriginalEstimateMinutes.ShouldBe(300);
        var line = TrackerIssueText.RangeLine(forecast.P15Minutes!.Value, forecast.P50Minutes!.Value, forecast.P85Minutes!.Value);
        request.Description.ShouldBe("Reports time out\n\n" + line);
        result.Value.EstimateSkipped.ShouldBeFalse();
    }

    [Fact]
    public async Task Create_TheRangeWithoutADescription_IsTheWholeDescription()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        await setting.Handler().HandleAsync(setting.Command(forecast, description: string.Empty, range: true), Ct);

        setting.Creator.Requests.Single().Description.ShouldStartWith("Прогноз Planner: ");
    }

    [Fact]
    public async Task Create_TheWordsOfTheRequestReplaceThoseOfTheForecast_AndASummaryIsOneLine()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        await setting.Handler().HandleAsync(
            setting.Command(forecast, summary: "  Export\r\nto\nExcel ", description: "Another text", type: " Bug "), Ct);

        var request = setting.Creator.Requests.Single();
        request.Summary.ShouldBe("Export to Excel");
        request.Description.ShouldBe("Another text");
        request.IssueTypeName.ShouldBe("Bug");
    }

    [Fact]
    public async Task Create_AnEmptyDescription_MeansNone()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        await setting.Handler().HandleAsync(setting.Command(forecast, description: string.Empty), Ct);

        setting.Creator.Requests.Single().Description.ShouldBeNull();
    }

    [Fact]
    public async Task Create_TheEstimateAskedForButNotGiven_IsReportedAsSkipped()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync(command: ForecastWorld.NewForecast(setting.World.Project.Id) with { UserEstimateMinutes = null });

        var result = await setting.Handler().HandleAsync(setting.Command(forecast, estimate: true), Ct);

        setting.Creator.Requests.Single().OriginalEstimateMinutes.ShouldBeNull();
        result.Value.EstimateSkipped.ShouldBeTrue();
    }

    [Fact]
    public async Task Create_WhatTheTrackerLeftOut_IsPassedOn()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        setting.Creator.Answer = new CreatedIssue("demo-950", null, ["export"], ["tech_debt"], EstimateSkipped: true);

        var result = await setting.Handler().HandleAsync(setting.Command(forecast, estimate: true), Ct);

        result.Value.Key.ShouldBe("DEMO-950");
        result.Value.Url.ShouldBeNull();
        result.Value.SkippedComponents.ShouldBe(["export"]);
        result.Value.SanitizedLabels.ShouldBe(["tech_debt"]);
        result.Value.EstimateSkipped.ShouldBeTrue();
        setting.Stored.LinkedExternalKey.ShouldBe("DEMO-950");
    }

    // ---- Preconditions ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_ByAStranger_IsProjectNotFound()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        var result = await setting.Handler(Guid.NewGuid()).HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        setting.ShouldBeUntouched();
    }

    [Fact]
    public async Task Create_FromSomebodyElsesForecast_IsNotFound_ForTheTeamLeadToo()
    {
        var setting = new Setting();
        var developer = setting.World.AddMember(ProjectRole.Developer);
        var forecast = await setting.ForecastAsync(developer);

        var result = await setting.Handler(setting.World.TeamLead).HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("forecast.not_found");
        setting.ShouldBeUntouched();
    }

    [Fact]
    public async Task Create_ByADeveloper_OfTheirOwnForecast_Works()
    {
        var setting = new Setting();
        var developer = setting.World.AddMember(ProjectRole.Developer);
        var forecast = await setting.ForecastAsync(developer);

        var result = await setting.Handler(developer).HandleAsync(setting.Command(forecast), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
    }

    [Fact]
    public async Task Create_FromARefusal_IsRefused_BeforeAnythingElseIsAskedOfTheConnection()
    {
        var setting = new Setting(historySize: 0, allow: false);
        var forecast = await setting.ForecastAsync();
        forecast.Status.ShouldBe(ForecastStatus.Abstained);

        var result = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("forecast.refused");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        setting.ShouldBeUntouched();
    }

    [Fact]
    public async Task Create_ALinkedForecast_IsAlreadyLinked()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        setting.Stored.LinkTo("DEMO-1", null, setting.World.World.Time.GetUtcNow());

        var result = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("forecast.already_linked");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        setting.Creator.Requests.ShouldBeEmpty();
        setting.Stored.LinkedSource.ShouldBe(LinkSource.Manual);
    }

    [Fact]
    public async Task Create_NotAllowedByTheOwner_IsDisabled_AndNothingIsAskedOfTheTracker()
    {
        var setting = new Setting(allow: false);
        var forecast = await setting.ForecastAsync();

        var result = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("tracker.issue_creation_disabled");
        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        setting.ShouldBeUntouched();
    }

    [Fact]
    public async Task Create_ATrackerThatCannot_IsUnsupported()
    {
        var incapable = new Setting(capable: false);
        var without = new Setting();

        var first = await incapable.Handler().HandleAsync(incapable.Command(await incapable.ForecastAsync()), Ct);
        var second = await without.Handler(creators: new FakeIssueCreatorFactory()).HandleAsync(without.Command(await without.ForecastAsync()), Ct);

        foreach (var result in new[] { first, second })
        {
            result.Error!.Code.ShouldBe("tracker.unsupported");
            result.Error.Type.ShouldBe(ErrorType.Validation);
        }

        incapable.ShouldBeUntouched();
        without.ShouldBeUntouched();
    }

    [Fact]
    public async Task Create_ATitleTooLongForASummary_AsksForOne_AndCutsNothing()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync(command: ForecastWorld.NewForecast(setting.World.Project.Id, new string('a', 256)));

        var refused = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        refused.Error!.Code.ShouldBe("validation.failed");
        refused.Error.FieldErrors!["summary"].ShouldBe(["too_long"]);
        setting.ShouldBeUntouched();

        var accepted = await setting.Handler().HandleAsync(setting.Command(forecast, summary: "Short"), Ct);

        accepted.IsSuccess.ShouldBeTrue(accepted.Error?.Code);
    }

    [Fact]
    public async Task Create_TheTrackerRefuses_TheErrorIsPassedOn_AndNothingIsSaved()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        setting.Creator.Answer = TrackerErrors.ValidationFailed(["Team is required."]);

        var result = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("tracker.validation_failed");
        ((IEnumerable<string>)result.Error.Extensions!["trackerMessages"]!).ShouldBe(["Team is required."]);
        setting.Stored.LinkedExternalKey.ShouldBeNull();
        setting.World.World.Audit.Records.ShouldBeEmpty();
        setting.Gate.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Create_WhenTheCredentialsCannotBeRead_SaysSo_AndAsksNothingOfTheTracker()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        var result = await setting.Handler(infos: new ConnectionInfoFactory(new LostKeysProtector())).HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("connection.credentials_unreadable");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        setting.ShouldBeUntouched();
        setting.Gate.Count.ShouldBe(0);
    }

    // ---- The issue is imported already ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(TargetSource.Worklog, ActualStatus.Available, 275)]
    [InlineData(TargetSource.Estimate, ActualStatus.Unavailable, null)]
    public async Task Create_TheIssueIsImportedAlready_LinksToIt_AndTakesItsLoggedTimeOnly(TargetSource source, ActualStatus status, int? actual)
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        var now = setting.World.World.Time.GetUtcNow();
        var imported = new IssueLinkTarget(Guid.NewGuid(), IsEligible: true, DeletedInTracker: false, now, source, 275);

        // An import ran between the answer of the tracker and the saving of the link.
        setting.World.Issues.Stored["DEMO-901"] = imported;

        var result = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Forecast.LinkedIssue!.IssueId.ShouldBe(imported.Id);
        result.Value.Forecast.ActualStatus.ShouldBe(status);
        (result.Value.Forecast.Actual?.EffortMinutes).ShouldBe(actual);
        setting.Stored.LinkedIssueId.ShouldBe(imported.Id);
        setting.Stored.ActualEffortMinutes.ShouldBe(actual);
        (setting.Stored.ActualFilledAt is not null).ShouldBe(actual is not null);
        setting.Stored.LinkedSource.ShouldBe(LinkSource.Created);
    }

    // ---- Created, but not saved -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_TheSaveFails_TheAnswerNamesTheKey_AndItIsLogged_WithoutTheTextOfAnything()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        var result = await setting.Handler(unitOfWork: new BrokenUnitOfWork()).HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("forecast.issue_created_not_linked");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        result.Error.Extensions!["issueKey"].ShouldBe("DEMO-901");
        var logged = setting.Log.Records.ShouldHaveSingleItem();
        logged.Level.ShouldBe(LogLevel.Error);
        logged.Message.ShouldContain("DEMO-901");
        logged.Message.ShouldContain(nameof(InvalidOperationException));
        logged.Message.ShouldNotContain("secret value of a row");
        logged.Message.ShouldNotContain("Export reports");
        setting.Gate.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Create_AConcurrentChangeOfTheForecast_IsAlsoNotLinked()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();

        var result = await setting.Handler(unitOfWork: new ConflictingUnitOfWork()).HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("forecast.issue_created_not_linked");
        result.Error.Extensions!["issueKey"].ShouldBe("DEMO-901");
    }

    [Fact]
    public async Task Create_LinkedByHandWhileTheTrackerWorked_KeepsThatLink_AndNamesTheNewKey()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        setting.Creator.WhileCreating = () =>
        {
            setting.Stored.LinkTo("DEMO-5", null, setting.World.World.Time.GetUtcNow());
            return Task.CompletedTask;
        };

        var result = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        result.Error!.Code.ShouldBe("forecast.issue_created_not_linked");
        result.Error.Extensions!["issueKey"].ShouldBe("DEMO-901");
        setting.Stored.LinkedExternalKey.ShouldBe("DEMO-5");
        setting.Stored.LinkedSource.ShouldBe(LinkSource.Manual);
        setting.World.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_TheCallerGoesAwayWhileTheTrackerWorks_TheLinkIsStillSaved()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        using var caller = new CancellationTokenSource();
        setting.Creator.WhileCreating = () => caller.CancelAsync();

        var result = await setting.Handler().HandleAsync(setting.Command(forecast), caller.Token);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        setting.Stored.LinkedExternalKey.ShouldBe("DEMO-901");

        // The creator gets the token of the request: it may stop before the issue is sent, never after (its own contract).
        setting.Creator.Tokens.Single().ShouldBe(caller.Token);
    }

    // ---- Twice at once ----------------------------------------------------------------------------------------------------

    // Starts a creation that stays "in the tracker" until the returned source is completed.
    private static async Task<(Task<Result<CreatedTrackerIssueDto>> First, TaskCompletionSource Release)> StartHeldAsync(
        Setting setting, ForecastDto forecast, IUnitOfWork? unitOfWork = null)
    {
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        setting.Creator.WhileCreating = async () =>
        {
            // Only the first call is held: a second one that got through must show as a failed assertion, not as a hanging test.
            if (Interlocked.Increment(ref calls) == 1)
            {
                inside.TrySetResult();
                await release.Task;
            }
        };

        var first = setting.Handler(unitOfWork: unitOfWork).HandleAsync(setting.Command(forecast), Ct);
        await inside.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        return (first, release);
    }

    private static async Task ShouldBeTurnedAwayAsync(Setting setting, ForecastDto forecast)
    {
        // At once: it completes while the first one is still inside the tracker.
        var second = await setting.Handler().HandleAsync(setting.Command(forecast), Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        second.Error!.Code.ShouldBe("forecast.creation_in_progress");
        second.Error.Type.ShouldBe(ErrorType.Conflict);
        setting.Creator.Requests.Count.ShouldBe(1);
        setting.Gate.Count.ShouldBe(1, "the one turned away takes nothing and frees nothing");
    }

    [Fact]
    public async Task Create_TwoRequestsAtOnce_TheSecondIsTurnedAway_AndAfterwardsTheForecastIsAlreadyLinked()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        var (first, release) = await StartHeldAsync(setting, forecast);

        await ShouldBeTurnedAwayAsync(setting, forecast);
        release.SetResult();

        (await first).IsSuccess.ShouldBeTrue();
        (await setting.Handler().HandleAsync(setting.Command(forecast), Ct)).Error!.Code.ShouldBe("forecast.already_linked");
        setting.Creator.Requests.Count.ShouldBe(1);
        setting.Gate.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Create_TheFirstOfTwoEndsUnavailable_OneRequestReachesTheTracker_AndOnlyANewRequestSendsAnother()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        setting.Creator.Answer = TrackerErrors.Unavailable();
        var (first, release) = await StartHeldAsync(setting, forecast);

        await ShouldBeTurnedAwayAsync(setting, forecast);
        release.SetResult();

        (await first).Error!.Code.ShouldBe("tracker.unavailable");
        setting.Creator.Requests.Count.ShouldBe(1);
        setting.Gate.Count.ShouldBe(0);

        setting.Creator.Answer = null;
        var again = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        again.IsSuccess.ShouldBeTrue(again.Error?.Code);
        setting.Creator.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Create_TheFirstOfTwoIsCreatedButNotLinked_OneRequestReachesTheTracker_AndOnlyANewRequestSendsAnother()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        var (first, release) = await StartHeldAsync(setting, forecast, new BrokenUnitOfWork());

        await ShouldBeTurnedAwayAsync(setting, forecast);
        release.SetResult();

        (await first).Error!.Code.ShouldBe("forecast.issue_created_not_linked");
        setting.Creator.Requests.Count.ShouldBe(1);
        setting.Gate.Count.ShouldBe(0);

        var again = await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        again.IsSuccess.ShouldBeTrue(again.Error?.Code);
        setting.Creator.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task Create_WhileTheAuthorCreates_AnotherMemberStillLearnsNothingOfTheForecast()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        var developer = setting.World.AddMember(ProjectRole.Developer);
        var (first, release) = await StartHeldAsync(setting, forecast);

        var other = await setting.Handler(developer).HandleAsync(setting.Command(forecast), Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        other.Error!.Code.ShouldBe("forecast.not_found");
        release.SetResult();
        (await first).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void Gate_TakesAForecastOnce_LetsOthersThrough_AndForgetsAFreeOne()
    {
        var gate = new ForecastIssueGate();
        var forecast = Guid.NewGuid();
        var user = Guid.NewGuid();
        var held = gate.TryEnter(forecast, user).ShouldNotBeNull();

        gate.TryEnter(forecast, user).ShouldBeNull();
        gate.TryEnter(Guid.NewGuid(), user).ShouldNotBeNull().Dispose();
        gate.Count.ShouldBe(1);

        held.Dispose();
        gate.Count.ShouldBe(0);

        var taken = gate.TryEnter(forecast, user).ShouldNotBeNull();
        held.Dispose();

        gate.Count.ShouldBe(1, "a second dispose frees nothing that was taken since");
        taken.Dispose();
        gate.Count.ShouldBe(0);
    }

    // ---- The link afterwards ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AfterCreation_Unlinking_AndLinkingByHand_SayTheLinkIsManual()
    {
        var setting = new Setting();
        var forecast = await setting.ForecastAsync();
        await setting.Handler().HandleAsync(setting.Command(forecast), Ct);

        var unlinked = await setting.World.Unlink().HandleAsync(new UnlinkForecastCommand(setting.World.Project.Id, forecast.Id), Ct);

        unlinked.Value.LinkedSource.ShouldBe(LinkSource.Manual);
        unlinked.Value.LinkedExternalKey.ShouldBeNull();

        await setting.Handler().HandleAsync(setting.Command(forecast), Ct);
        setting.Stored.LinkedSource.ShouldBe(LinkSource.Created);
        setting.World.Issues.Stored["DEMO-1"] = new Abstractions.Persistence.IssueLinkTarget(Guid.NewGuid(), false, false, null, null, null);
        var relinked = await setting.World.Link().HandleAsync(new LinkForecastCommand(setting.World.Project.Id, forecast.Id, "DEMO-1"), Ct);

        relinked.Value.LinkedSource.ShouldBe(LinkSource.Manual);
    }

    // ---- Limits and texts -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("summary", "", "required")]
    [InlineData("summary", " \r\n ", "required")]
    [InlineData("issueTypeName", "  ", "required")]
    public async Task Validator_ABlankValueThatWasSent_IsRequired(string field, string value, string code)
    {
        var command = new CreateTrackerIssueCommand(
            Guid.NewGuid(), Guid.NewGuid(), field == "summary" ? value : null, null, field == "issueTypeName" ? value : null, false, false);

        var result = await new CreateTrackerIssueValidator().ValidateAsync(command, Ct);

        var error = result.Errors.ShouldHaveSingleItem();
        error.PropertyName.ShouldBe(field, StringCompareShould.IgnoreCase);
        error.ErrorCode.ShouldBe(code);
    }

    [Theory]
    [InlineData(255, 32_000, 100, true)]
    [InlineData(256, 0, 1, false)]
    [InlineData(1, 32_001, 1, false)]
    [InlineData(1, 0, 101, false)]
    public async Task Validator_TheLimitsOfTheInput(int summary, int description, int type, bool valid)
    {
        var command = new CreateTrackerIssueCommand(
            Guid.NewGuid(), Guid.NewGuid(), new string('s', summary), new string('d', description), new string('t', type), true, true);

        var result = await new CreateTrackerIssueValidator().ValidateAsync(command, Ct);

        result.IsValid.ShouldBe(valid);
        if (!valid)
        {
            result.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe("too_long");
        }
    }

    [Fact]
    public async Task Validator_EverythingMissing_IsFine_AndTheLengthIsOfTheNormalizedSummary()
    {
        var empty = new CreateTrackerIssueCommand(Guid.NewGuid(), Guid.NewGuid(), null, null, null, false, false);
        var padded = empty with { Summary = "  " + new string('s', 254) + "\r\n" };

        (await new CreateTrackerIssueValidator().ValidateAsync(empty, Ct)).IsValid.ShouldBeTrue();
        (await new CreateTrackerIssueValidator().ValidateAsync(padded, Ct)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData(" a\nb\rc\r\nd ", "a b c d")]
    [InlineData("a\tb\u2028c", "a b c")]
    public void Summary_IsOneLine(string text, string expected)
        => TrackerIssueText.NormalizeSummary(text).ShouldBe(expected);

    [Theory]
    [InlineData(45, 120, 135, "Прогноз Planner: 45 хв – 2 год 15 хв (P15–P85), медіана 2 год.")]
    [InlineData(60, 90, 6000, "Прогноз Planner: 1 год – 100 год (P15–P85), медіана 1 год 30 хв.")]
    public void RangeLine_IsOneLineInUkrainian(int p15, int p50, int p85, string expected)
        => TrackerIssueText.RangeLine(p15, p50, p85).ShouldBe(expected);

    [Fact]
    public void Labels_WhitespaceBecomesUnderscore_BlanksAndDoublesGo()
    {
        var (labels, changed) = TrackerLabels.Sanitize(["tech debt", "api", " ", "tech_debt", "a\tb c", "api"]);

        labels.ShouldBe(["tech_debt", "api", "a_b_c"]);
        changed.ShouldBe(["tech_debt", "a_b_c"]);
    }

    [Fact]
    public void TrackerMessages_AreCleanedLines_WithoutAddresses_AndLimited()
    {
        var error = TrackerErrors.ValidationFailed(
            ["  Ann <ann.smith@corp.example>\r\n\tcannot do that  ", string.Empty, "same", "same", new string('x', 500), .. Enumerable.Range(0, 20).Select(i => $"m{i}")]);

        var messages = ((IEnumerable<string>)error.Extensions!["trackerMessages"]!).ToList();
        messages.Count.ShouldBe(10);
        messages[0].ShouldBe("Ann <***> cannot do that");
        messages[1].ShouldBe("same");
        messages[2].Length.ShouldBe(300);
    }

    [Fact]
    public void CommandsAndRequests_DoNotPrintTheirTexts()
    {
        var request = new CreateIssueRequest("DEMO", "Secret summary", "Secret text", "Secret type", ["Secret component"], ["Secret label"], 5);
        var command = new CreateTrackerIssueCommand(Guid.NewGuid(), Guid.NewGuid(), "Secret summary", "Secret text", "Secret type", true, true);

        request.ToString().ShouldNotContain("Secret");
        command.ToString().ShouldNotContain("Secret");
        command.ToString().ShouldContain(command.ForecastId.ToString());
    }

    // ---- The setting of the connection ------------------------------------------------------------------------------------

    private static UpdateConnectionSettingsHandler Settings(Setting setting, Guid? userId = null)
        => new(
            new FakeCurrentUser(userId ?? setting.World.TeamLead),
            setting.World.World.Connections,
            setting.World.World.Adapters,
            setting.World.World.Audit,
            setting.World.World.Time);

    [Fact]
    public async Task Settings_TheOwnerSwitchesCreationOnAndOff_EachChangeIsRecordedOnce_NotInAProject()
    {
        var setting = new Setting(allow: false);
        var id = setting.Connection.Id;

        var on = await Settings(setting).HandleAsync(new UpdateConnectionSettingsCommand(id, true), Ct);
        await Settings(setting).HandleAsync(new UpdateConnectionSettingsCommand(id, true), Ct);
        var off = await Settings(setting).HandleAsync(new UpdateConnectionSettingsCommand(id, false), Ct);

        on.Value.AllowIssueCreation.ShouldBeTrue();
        on.Value.CanCreateIssues.ShouldBeTrue();
        off.Value.AllowIssueCreation.ShouldBeFalse();
        setting.Audit.Select(record => record.Action).ShouldBe(["connection.issue_creation_enabled", "connection.issue_creation_disabled"]);
        setting.Audit.ShouldAllBe(record => record.ProjectId == null && record.TargetId == id.ToString() && record.Details == null);
    }

    [Fact]
    public async Task Settings_OfSomebodyElsesConnection_IsNotFound_ForAMemberOfItsProjectToo()
    {
        var setting = new Setting(allow: false);
        var developer = setting.World.AddMember(ProjectRole.Developer);

        var result = await Settings(setting, developer).HandleAsync(new UpdateConnectionSettingsCommand(setting.Connection.Id, true), Ct);

        result.Error!.Code.ShouldBe("connection.not_found");
        setting.Connection.AllowIssueCreation.ShouldBeFalse();
        setting.World.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Settings_OnForATrackerThatCannot_IsUnsupported_OffIsAlwaysPossible()
    {
        var setting = new Setting(allow: true, capable: false);

        var on = await Settings(setting).HandleAsync(new UpdateConnectionSettingsCommand(setting.Connection.Id, true), Ct);
        var off = await Settings(setting).HandleAsync(new UpdateConnectionSettingsCommand(setting.Connection.Id, false), Ct);

        on.Error!.Code.ShouldBe("tracker.unsupported");
        off.IsSuccess.ShouldBeTrue(off.Error?.Code);
        setting.Connection.AllowIssueCreation.ShouldBeFalse();
    }

    [Fact]
    public async Task Settings_AMissingValue_IsRequired()
    {
        var result = await new UpdateConnectionSettingsValidator().ValidateAsync(new UpdateConnectionSettingsCommand(Guid.NewGuid(), null), Ct);

        result.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe("required");
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task ListsAndProjects_SayWhetherAnIssueCanBeCreated(bool allow, bool capable, bool supported)
    {
        var setting = new Setting(allow: allow, capable: capable);
        var world = setting.World.World;

        var connections = await new ListConnectionsHandler(world.CurrentUser, world.Queries, world.Adapters).HandleAsync(new ListConnectionsQuery(), Ct);
        var project = await world.Dtos.CreateAsync((await world.ProjectQueries.GetDetailsAsync(setting.World.Project.Id, Ct))!, Ct);

        var connection = connections.Value.ShouldHaveSingleItem();
        connection.AllowIssueCreation.ShouldBe(allow);
        connection.CanCreateIssues.ShouldBe(capable);
        project.Capabilities.SupportsIssueCreation.ShouldBe(supported);
    }
}
