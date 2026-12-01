using Planner.Application.Abstractions.Persistence;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Application.Common;
using Planner.Application.Features.Backlog;
using Planner.Application.Features.Forecasts;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 17 (UC-12): the open issues of the tracker and the forecasts made from them.</summary>
[Trait("UC", "UC-12")]
public class BacklogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Setting
    {
        public Setting(bool backlog = true, bool sprints = true)
        {
            World = new ForecastWorld();
            World.World.Adapter.Capabilities = new TrackerCapabilities(true, true, sprints, false, 100, SupportsBacklog: backlog);
            // Every key the test asks for is an open issue unless the test says otherwise.
            World.World.Adapter.IssueByKey = key => Result.Success<TrackerIssue?>(Open(key));
        }

        public ForecastWorld World { get; }

        public ScriptedTrackerAdapter Adapter => World.World.Adapter;

        public Guid ProjectId => World.Project.Id;

        public BacklogForecastGate Gate { get; } = new();

        public List<Prediction> Saved => World.Predictions.Items;

        private FakeProjectAccess Access(Guid? userId)
            => new(new FakeCurrentUser(userId ?? World.TeamLead), World.World.Projects);

        private BacklogForecaster Forecaster()
            => new(World.Factory(), World.Predictions, World.Issues, Gate, World.World.Audit, World.World.UnitOfWork, World.World.Time);

        public Task<Result<BacklogDto>> List(
            string? scope = null, string? text = null, int? limit = null, int? offset = null, Guid? userId = null)
            => new GetBacklogHandler(Access(userId), World.Resolver)
                .HandleAsync(new GetBacklogQuery(ProjectId, scope, text, limit, offset), Ct);

        public Task<Result<BacklogForecastDto>> Create(string key, bool confident = false, Guid? userId = null)
            => new CreateForecastFromBacklogHandler(Access(userId), World.Resolver, Forecaster(), World.Mapper)
                .HandleAsync(new CreateForecastFromBacklogCommand(ProjectId, key, confident), Ct);

        public Task<Result<BacklogBatchDto>> Batch(IReadOnlyList<string?> keys, bool confident = false, Guid? userId = null)
            => new CreateForecastsFromBacklogHandler(Access(userId), World.Resolver, Forecaster())
                .HandleAsync(new CreateForecastsFromBacklogCommand(ProjectId, keys, confident), Ct);
    }

    private static TrackerIssue Open(
        string key, string type = "Story", int? estimateMinutes = 240, string title = "Export reports to Excel", bool done = false)
    {
        var created = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        return new TrackerIssue(
            "10716", key, type, "Medium", null, title, "Reports time out", [" Export ", "export"], ["Excel"], created, created,
            done, done ? created : null, false, done ? "Done" : null, estimateMinutes, null, 5m,
            new CreationSnapshot(type, [], [], "The title it was created with", string.Empty), SnapshotQuality.Reliable,
            "acc-1", 5m, [], []);
    }

    // ---- The list --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task List_AsksTheTracker_WithTheDefaults_AndGivesItsIssuesAsTheyAre()
    {
        var setting = new Setting();
        setting.Adapter.BacklogResult = new TrackerBacklogPage(
            [new TrackerBacklogIssue("DEMO-9", "Title", new string('d', 30_000), "Story", ["api"], ["one"], 90, "To Do", "Sprint 1", 1)], true);

        var result = await setting.List(text: "  export ");

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Offset.ShouldBe(0);
        result.Value.Limit.ShouldBe(50);
        result.Value.HasMore.ShouldBeTrue();
        var item = result.Value.Items.ShouldHaveSingleItem();
        item.ExternalKey.ShouldBe("DEMO-9");
        item.Description.Length.ShouldBe(CreateForecastValidator.MaxDescriptionLength);
        item.OriginalEstimateMinutes.ShouldBe(90);
        item.SprintName.ShouldBe("Sprint 1");
        item.Position.ShouldBe(1);

        var asked = setting.Adapter.BacklogQueries.ShouldHaveSingleItem();
        asked.ProjectKey.ShouldBe("DEMO");
        asked.Query.ShouldBe(new BacklogQuery(BacklogScope.Backlog, "export", 0, 50));
        setting.Saved.ShouldBeEmpty();
        setting.World.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task List_PassesTheScopeOffsetAndLimit_AndABlankTextIsNone()
    {
        var setting = new Setting();

        await setting.List("activeSprint", "   ", 7, 14);

        setting.Adapter.BacklogQueries.Single().Query.ShouldBe(new BacklogQuery(BacklogScope.ActiveSprint, null, 14, 7));
    }

    [Fact]
    public async Task List_AnyMemberMay_AStrangerGetsProjectNotFound()
    {
        var setting = new Setting();
        var developer = setting.World.AddMember(ProjectRole.Developer);

        (await setting.List(userId: developer)).IsSuccess.ShouldBeTrue();
        (await setting.List(userId: Guid.NewGuid())).Error!.Code.ShouldBe("project.not_found");

        setting.Adapter.BacklogQueries.Count.ShouldBe(1);
    }

    [Fact]
    public async Task List_ATrackerThatCannot_IsUnsupported_AndOneWithoutSprintsRefusesTheSprintScope()
    {
        var without = new Setting(backlog: false);
        (await without.List()).Error!.Code.ShouldBe(TrackerErrors.UnsupportedCode);
        without.Adapter.BacklogQueries.ShouldBeEmpty();

        var noSprints = new Setting(sprints: false);
        (await noSprints.List("activeSprint")).Error!.Code.ShouldBe(TrackerErrors.SprintScopeUnsupportedCode);
        (await noSprints.List("backlog")).IsSuccess.ShouldBeTrue();
        noSprints.Adapter.BacklogQueries.Count.ShouldBe(1);
    }

    [Fact]
    public async Task List_AFailureOfTheTracker_IsTheAnswer()
    {
        var setting = new Setting();
        setting.Adapter.BacklogResult = TrackerErrors.RateLimited();

        (await setting.List()).Error!.Code.ShouldBe(TrackerErrors.RateLimitedCode);
    }

    [Theory]
    [InlineData(null, null, null, null, true)]
    [InlineData("backlog", "x", 1, 0, true)]
    [InlineData("activeSprint", "", 100, 1000, true)]
    [InlineData("ActiveSprint", null, null, null, false)]
    [InlineData("sprint", null, null, null, false)]
    [InlineData(null, null, 0, null, false)]
    [InlineData(null, null, 101, null, false)]
    [InlineData(null, null, null, -1, false)]
    [InlineData(null, null, null, 1001, false)]
    public async Task ListValidator_Bounds(string? scope, string? text, int? limit, int? offset, bool valid)
        => (await new GetBacklogValidator().ValidateAsync(new GetBacklogQuery(Guid.NewGuid(), scope, text, limit, offset), Ct))
            .IsValid.ShouldBe(valid);

    [Fact]
    public async Task ListValidator_ALongText_IsRefused_AndTheQueryNeverPrintsIt()
    {
        var query = new GetBacklogQuery(Guid.NewGuid(), null, new string('s', 201), null, null);

        var result = await new GetBacklogValidator().ValidateAsync(query, Ct);

        result.Errors.Single().ErrorCode.ShouldBe("too_long");
        query.ToString().ShouldNotContain("sss");
    }

    // ---- One forecast ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_ForecastsTheIssueAsTheTrackerHasIt_AndLinksIt()
    {
        var setting = new Setting();

        var result = await setting.Create(" demo-716 ");

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Reused.ShouldBeFalse();
        var forecast = result.Value.Forecast;
        forecast.Status.ShouldBe(ForecastStatus.Ok);
        forecast.Input.Title.ShouldBe("Export reports to Excel");
        forecast.Input.Description.ShouldBe("Reports time out");
        forecast.Input.IssueType.ShouldBe("story");
        forecast.Input.Components.ShouldBe(["export"]);
        forecast.Input.Labels.ShouldBe(["excel"]);
        forecast.Input.UserEstimateMinutes.ShouldBe(240);
        forecast.Risk.ShouldNotBeNull();
        forecast.LinkedExternalKey.ShouldBe("DEMO-716");
        forecast.LinkedSource.ShouldBe(LinkSource.Backlog);
        forecast.ActualStatus.ShouldBe(ActualStatus.Pending);
        forecast.ConfidentInTask.ShouldBeFalse();
        setting.Adapter.KeysAsked.ShouldBe(["DEMO-716"]);

        var stored = setting.Saved.ShouldHaveSingleItem();
        stored.CreatedByUserId.ShouldBe(setting.World.TeamLead);
        var records = setting.World.World.Audit.Records;
        records.Select(record => record.Action).ShouldBe([AuditActions.PredictionCreated, AuditActions.PredictionLinked]);
        records[1].Details!.Keys.Order().ShouldBe(["issueKey", "resolved", "source"]);
        records[1].Details!["source"].ShouldBe("backlog");
        setting.Gate.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Create_ConfidentInTask_UsesTheFinalFeatures()
    {
        var setting = new Setting();

        var result = await setting.Create("DEMO-716", confident: true);

        result.Value.Forecast.ConfidentInTask.ShouldBeTrue();
        setting.Saved.Single().FeatureVariant.ShouldBe(FeatureVariant.Final);
    }

    [Fact]
    public async Task Create_GivesTheSameNumbers_AsTheFormWithTheSameInput()
    {
        var setting = new Setting();
        var form = (await setting.World.Create().HandleAsync(
            new CreateForecastCommand(setting.ProjectId, "Export reports to Excel", "Reports time out", "Story", ["Export"], ["Excel"], 240), Ct)).Value;

        var backlog = (await setting.Create("DEMO-716")).Value.Forecast;

        (backlog.P15Minutes, backlog.P50Minutes, backlog.P85Minutes).ShouldBe((form.P15Minutes, form.P50Minutes, form.P85Minutes));
        backlog.Analogs.Select(analog => analog.IssueId).ShouldBe(form.Analogs.Select(analog => analog.IssueId));
    }

    [Fact]
    public async Task Create_ARefusal_IsSaved_AndNotLinked_SoTheNextCallMakesANewOne()
    {
        var setting = new Setting();
        setting.Adapter.IssueByKey = key => Result.Success<TrackerIssue?>(Open(key, type: "Spike"));

        var first = (await setting.Create("DEMO-716")).Value;
        var second = (await setting.Create("DEMO-716")).Value;

        first.Forecast.Status.ShouldBe(ForecastStatus.Abstained);
        first.Forecast.Abstain!.Reason.ShouldBe(AbstainReason.NoHistory);
        first.Forecast.LinkedExternalKey.ShouldBeNull();
        first.Forecast.LinkedSource.ShouldBe(LinkSource.Manual);
        second.Reused.ShouldBeFalse();
        second.Forecast.Id.ShouldNotBe(first.Forecast.Id);
        setting.World.World.Audit.Records.Select(record => record.Action).Distinct().ShouldBe([AuditActions.PredictionCreated]);
    }

    [Fact]
    public async Task Create_Again_ReturnsTheSameForecast_WithoutAskingTheTracker_WhateverTheSwitch()
    {
        var setting = new Setting();
        var first = (await setting.Create("DEMO-716")).Value;
        setting.Adapter.IssueByKey = _ => TrackerErrors.Unavailable();

        var again = await setting.Create("demo-716", confident: true);

        again.IsSuccess.ShouldBeTrue(again.Error?.Code);
        again.Value.Reused.ShouldBeTrue();
        again.Value.Forecast.Id.ShouldBe(first.Forecast.Id);
        again.Value.Forecast.ConfidentInTask.ShouldBeFalse("the stored forecast is returned as it is");
        setting.Saved.Count.ShouldBe(1);
        setting.Adapter.KeysAsked.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Create_AForecastLinkedByHand_IsReusedToo()
    {
        var setting = new Setting();
        var manual = (await setting.World.Create().HandleAsync(ForecastWorld.NewForecast(setting.ProjectId), Ct)).Value;
        setting.Saved.Single().LinkTo("DEMO-716", null, setting.World.World.Time.GetUtcNow());

        var result = (await setting.Create("DEMO-716")).Value;

        result.Reused.ShouldBeTrue();
        result.Forecast.Id.ShouldBe(manual.Id);
        result.Forecast.LinkedSource.ShouldBe(LinkSource.Manual);
    }

    [Fact]
    public async Task Create_WhenTheOwnForecastHasItsActualTime_IsAlreadyResolved()
    {
        var setting = new Setting();
        await setting.Create("DEMO-716");
        setting.Saved.Single().ApplyActual(100, setting.World.World.Time.GetUtcNow());

        var result = await setting.Create("DEMO-716");

        result.Error!.Code.ShouldBe(ForecastErrors.AlreadyResolvedCode);
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        setting.Saved.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Create_ADoneIssue_IsAlreadyResolved_AndNothingIsSaved()
    {
        var setting = new Setting();
        setting.Adapter.IssueByKey = key => Result.Success<TrackerIssue?>(Open(key, done: true));

        var result = await setting.Create("DEMO-716");

        result.Error!.Code.ShouldBe(ForecastErrors.AlreadyResolvedCode);
        setting.Saved.ShouldBeEmpty();
        setting.World.World.Audit.Records.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_AnUnknownKey_IsNotFoundInTheTracker_AndATrackerFailureIsTheAnswer()
    {
        var setting = new Setting();
        setting.Adapter.IssueByKey = key => key == "DEMO-1" ? Result.Success<TrackerIssue?>(null) : TrackerErrors.CredentialsRejected();

        var unknown = await setting.Create("DEMO-1");
        var rejected = await setting.Create("DEMO-2");

        unknown.Error!.Code.ShouldBe(BacklogErrors.IssueNotFoundInTrackerCode);
        unknown.Error.Type.ShouldBe(ErrorType.NotFound);
        rejected.Error!.Code.ShouldBe(TrackerErrors.CredentialsRejectedCode);
        setting.Saved.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_AKeyOfAnotherProject_AStranger_AndATrackerWithoutABacklog_NeverReachTheTracker()
    {
        var setting = new Setting();
        var without = new Setting(backlog: false);

        var wrong = await setting.Create("OTHER-1");
        var stranger = await setting.Create("DEMO-1", userId: Guid.NewGuid());
        var unsupported = await without.Create("DEMO-1");

        wrong.Error!.FieldErrors!["externalKey"].ShouldBe(["wrong_project"]);
        stranger.Error!.Code.ShouldBe("project.not_found");
        unsupported.Error!.Code.ShouldBe(TrackerErrors.UnsupportedCode);
        setting.Adapter.KeysAsked.ShouldBeEmpty();
        without.Adapter.KeysAsked.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_EveryUserHasTheirOwnForecast_OfTheSameIssue()
    {
        var setting = new Setting();
        var developer = setting.World.AddMember(ProjectRole.Developer);
        var leads = (await setting.Create("DEMO-716")).Value;

        var developers = (await setting.Create("DEMO-716", userId: developer)).Value;

        developers.Reused.ShouldBeFalse();
        developers.Forecast.Id.ShouldNotBe(leads.Forecast.Id);
        setting.Saved.Select(forecast => forecast.CreatedByUserId).ShouldBe([setting.World.TeamLead, developer]);
    }

    [Fact]
    public async Task Create_TextsOfTheTrackerBeyondTheLimitsOfTheForm_AreCut_AndAnImpossibleEstimateIsLeftOut()
    {
        var setting = new Setting();
        setting.Adapter.IssueByKey = key => Result.Success<TrackerIssue?>(Open(key, estimateMinutes: 0, title: new string('t', 299) + "\U0001F600") with
        {
            DescriptionPlain = new string('d', 25_000),
            Components = [.. Enumerable.Range(0, 25).Select(i => $"c{i:00}")],
            Labels = [new string('l', 150)],
        });

        var input = (await setting.Create("DEMO-716")).Value.Forecast.Input;

        input.Title.ShouldBe(new string('t', 299), "half of a surrogate pair is not kept");
        input.Description!.Length.ShouldBe(20_000);
        input.Components.Count.ShouldBe(20);
        input.Labels.ShouldHaveSingleItem().Length.ShouldBe(100);
        input.UserEstimateMinutes.ShouldBeNull();
    }

    [Theory]
    [InlineData(null, "required")]
    [InlineData("  ", "required")]
    [InlineData("DEMO", "invalid_format")]
    [InlineData("DEMO-1 OR 1", "invalid_format")]
    public async Task CreateValidator_TheKey(string? key, string code)
    {
        var result = await new CreateForecastFromBacklogValidator()
            .ValidateAsync(new CreateForecastFromBacklogCommand(Guid.NewGuid(), key), Ct);

        result.Errors.Single().ErrorCode.ShouldBe(code);
    }

    // ---- A batch ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Batch_GivesOneAnswerPerKey_InOrder_AndAFailureDoesNotUndoTheOthers()
    {
        var setting = new Setting();
        setting.Adapter.IssueByKey = key => key switch
        {
            "DEMO-2" => Result.Success<TrackerIssue?>(null),
            "DEMO-3" => Result.Success<TrackerIssue?>(Open(key, done: true)),
            "DEMO-4" => Result.Success<TrackerIssue?>(Open(key, type: "Spike")),
            _ => Result.Success<TrackerIssue?>(Open(key)),
        };

        var result = await setting.Batch(["demo-1", "DEMO-2", "DEMO-3", "DEMO-4", "bad", null, "OTHER-1", "DEMO-1", "DEMO-5"]);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        var items = result.Value.Items;
        items.Select(item => item.ExternalKey).ShouldBe(["DEMO-1", "DEMO-2", "DEMO-3", "DEMO-4", "bad", "", "OTHER-1", "DEMO-1", "DEMO-5"]);
        items.Select(item => item.Error?.Code).ShouldBe(
        [
            null, BacklogErrors.IssueNotFoundInTrackerCode, ForecastErrors.AlreadyResolvedCode, null,
            "validation.failed", "validation.failed", "validation.failed", null, null,
        ]);
        items[4].Error!.Errors!["externalKey"].ShouldBe(["invalid_format"]);
        items[5].Error!.Errors!["externalKey"].ShouldBe(["required"]);
        items[6].Error!.Errors!["externalKey"].ShouldBe(["wrong_project"]);

        items[0].ShouldSatisfyAllConditions(
            item => item.ForecastStatus.ShouldBe(ForecastStatus.Ok),
            item => item.Linked.ShouldBeTrue(),
            item => item.Reused.ShouldBeFalse());
        items[3].ForecastStatus.ShouldBe(ForecastStatus.Abstained);
        items[3].Linked.ShouldBeFalse();
        items[7].Reused.ShouldBeTrue("the second of two equal keys");
        items[7].ForecastId.ShouldBe(items[0].ForecastId);
        items[1].ForecastId.ShouldBeNull();
        setting.Saved.Count.ShouldBe(3);
        setting.Gate.Count.ShouldBe(0);
    }

    [Theory]
    [InlineData("tracker.unavailable")]
    [InlineData("tracker.rate_limited")]
    [InlineData("tracker.credentials_rejected")]
    public async Task Batch_AfterAFailureOfTheTrackerItself_ItIsNotAskedAgain_ButOwnForecastsAreStillReturned(string code)
    {
        var setting = new Setting();
        await setting.Create("DEMO-3");
        setting.Adapter.KeysAsked.Clear();
        var failure = code == TrackerErrors.UnavailableCode ? TrackerErrors.Unavailable()
            : code == TrackerErrors.RateLimitedCode ? TrackerErrors.RateLimited()
            : TrackerErrors.CredentialsRejected();
        setting.Adapter.IssueByKey = key => key == "DEMO-1" ? Result.Success<TrackerIssue?>(Open(key)) : failure;

        var items = (await setting.Batch(["DEMO-1", "DEMO-2", "DEMO-3", "DEMO-4"])).Value.Items;

        items.Select(item => item.Error?.Code).ShouldBe([null, code, null, code]);
        items[2].Reused.ShouldBeTrue();
        setting.Adapter.KeysAsked.ShouldBe(["DEMO-1", "DEMO-2"]);
    }

    [Fact]
    public async Task Batch_AFailureOfOneIssue_DoesNotStopTheOthers()
    {
        var setting = new Setting();
        setting.Adapter.IssueByKey = key => key == "DEMO-1" ? TrackerErrors.PermissionDenied() : Result.Success<TrackerIssue?>(Open(key));

        var items = (await setting.Batch(["DEMO-1", "DEMO-2"])).Value.Items;

        items.Select(item => item.Error?.Code).ShouldBe([TrackerErrors.PermissionDeniedCode, null]);
    }

    [Fact]
    public async Task Batch_OneSwitchForAll_AndTheErrorsOfTheWholeRequest()
    {
        var setting = new Setting();

        await setting.Batch(["DEMO-1", "DEMO-2"], confident: true);

        setting.Saved.ShouldAllBe(forecast => forecast.FeatureVariant == FeatureVariant.Final);
        (await setting.Batch(["DEMO-1"], userId: Guid.NewGuid())).Error!.Code.ShouldBe("project.not_found");
        (await new Setting(backlog: false).Batch(["DEMO-1"])).Error!.Code.ShouldBe(TrackerErrors.UnsupportedCode);
    }

    [Theory]
    [InlineData(0, "required")]
    [InlineData(1, null)]
    [InlineData(30, null)]
    [InlineData(31, "too_many")]
    public async Task BatchValidator_BetweenOneAndThirtyKeys(int count, string? code)
    {
        var keys = Enumerable.Range(1, count).Select(i => (string?)$"DEMO-{i}").ToList();

        var result = await new CreateForecastsFromBacklogValidator()
            .ValidateAsync(new CreateForecastsFromBacklogCommand(Guid.NewGuid(), keys), Ct);

        result.Errors.SingleOrDefault()?.ErrorCode.ShouldBe(code);
        result.IsValid.ShouldBe(code is null);
    }

    // ---- The gate --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Gate_ASecondRequestForTheSameIssueWaits_OthersDoNot_AndNothingIsLeftBehind()
    {
        var gate = new BacklogForecastGate();
        var project = Guid.NewGuid();
        var user = Guid.NewGuid();
        var first = await gate.EnterAsync(project, user, "DEMO-1", Ct);

        var second = gate.EnterAsync(project, user, "DEMO-1", Ct);
        var other = await gate.EnterAsync(project, Guid.NewGuid(), "DEMO-1", Ct);
        using var cancelled = new CancellationTokenSource();
        var given = gate.EnterAsync(project, user, "DEMO-1", cancelled.Token);

        second.IsCompleted.ShouldBeFalse();
        await cancelled.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => given);

        first.Dispose();
        first.Dispose();
        (await second).Dispose();
        other.Dispose();
        gate.Count.ShouldBe(0);
    }
}
