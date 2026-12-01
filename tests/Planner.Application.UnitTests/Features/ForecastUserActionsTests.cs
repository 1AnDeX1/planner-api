using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Predictions;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>
/// Plan 17a (ADR 0019): the actions of the user are state of the forecast. What a recalculation does with a part that is left out, sent as null
/// or sent with a value; the notes; refusals; the stored added issues that no longer can count.
/// </summary>
[Trait("UC", "UC-03")]
public class ForecastUserActionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Optional<IReadOnlyList<ExcludedAnalogInput>?> Excluded(params ExcludedAnalogInput[]? items)
        => Optional.Of<IReadOnlyList<ExcludedAnalogInput>?>(items);

    private static Optional<IReadOnlyList<Guid>?> Forced(params Guid[]? ids) => Optional.Of<IReadOnlyList<Guid>?>(ids);

    private static Optional<int?> Estimate(int? minutes) => Optional.Of(minutes);

    private static RecalculateForecastCommand Command(
        ForecastWorld world,
        Guid forecastId,
        Optional<IReadOnlyList<ExcludedAnalogInput>?> excluded = default,
        Optional<IReadOnlyList<Guid>?> forced = default,
        Optional<int?> estimate = default)
        => new(world.Project.Id, forecastId, excluded, forced, estimate);

    private static async Task<ForecastDto> CreatedAsync(ForecastWorld world)
    {
        var result = await world.Create().HandleAsync(ForecastWorld.NewForecast(world.Project.Id), Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    private static async Task<ForecastDto> RecalculatedAsync(ForecastWorld world, RecalculateForecastCommand command)
    {
        var result = await world.Recalculate().HandleAsync(command, Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    private static Guid Outsider(ForecastWorld world, ForecastDto forecast)
        => world.History.Snapshot.Issues.Select(issue => issue.Id).Except(forecast.Analogs.Select(analog => analog.IssueId)).First();

    // A forecast with one exclusion (reason and note), one added issue and an estimate of 240.
    private static async Task<(ForecastDto Forecast, Guid ExcludedId, Guid ForcedId)> ActedAsync(ForecastWorld world)
    {
        var created = await CreatedAsync(world);
        var excludedId = created.Analogs[0].IssueId;
        var forcedId = Outsider(world, created);
        var acted = await RecalculatedAsync(
            world,
            Command(world, created.Id, Excluded(new ExcludedAnalogInput(excludedId, "anomaly", "mine")), Forced(forcedId), Estimate(240)));
        world.World.Audit.Records.Clear();
        return (acted, excludedId, forcedId);
    }

    private static void ShouldHold(ForecastDto forecast, Guid[] excluded, Guid[] forced, int? estimate)
    {
        forecast.UserActions.Excluded.Select(item => item.IssueId).ShouldBe(excluded);
        forecast.UserActions.Forced.ShouldBe(forced);
        forecast.Input.UserEstimateMinutes.ShouldBe(estimate);
    }

    // ---- creation ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_HasNoActions_AlsoWhenItIsARefusal()
    {
        var world = new ForecastWorld();
        var ok = await CreatedAsync(world);
        world.SetHistory([]);
        var refusal = await CreatedAsync(world);

        refusal.Status.ShouldBe(ForecastStatus.Abstained);
        foreach (var forecast in new[] { ok, refusal })
        {
            forecast.UserActions.Excluded.ShouldBeEmpty();
            forecast.UserActions.Forced.ShouldBeEmpty();
        }
    }

    // ---- left out, sent as null, sent with a value ----------------------------------------------------------------------

    [Fact]
    public async Task NothingSent_KeepsEverything_AndAuditsOnlyTheRecalculation()
    {
        var world = new ForecastWorld();
        var (before, excludedId, forcedId) = await ActedAsync(world);

        var after = await RecalculatedAsync(world, Command(world, before.Id));

        after.Revision.ShouldBe(before.Revision + 1);
        ShouldHold(after, [excludedId], [forcedId], 240);
        after.UserActions.Excluded.Single().ShouldBe(new UserExclusionDto(excludedId, ExclusionReason.Anomaly, "mine"));
        world.Engine.LastRequest!.Excluded.ShouldBe([excludedId]);
        world.Engine.LastRequest.Forced.ShouldBe([forcedId]);
        world.Engine.LastRequest.UserEstimateMinutes.ShouldBe(240);
        after.AnalogCount.ShouldBe(before.AnalogCount);
        after.Analogs.Single(a => a.IssueId == excludedId).ExclusionNote.ShouldBe("mine");
        after.Analogs.Single(a => a.IssueId == forcedId).AddedManually.ShouldBeTrue();
        world.World.Audit.Records.Select(r => r.Action).ShouldBe([AuditActions.PredictionRecalculated]);
        world.World.Audit.Records.Single().Details!.ContainsKey("skippedForcedIssueIds").ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Excluded_SentEmptyOrNull_ClearsOnlyTheExclusions(bool asNull)
    {
        var world = new ForecastWorld();
        var (before, excludedId, forcedId) = await ActedAsync(world);

        var after = await RecalculatedAsync(world, Command(world, before.Id, excluded: asNull ? Excluded(null) : Excluded()));

        ShouldHold(after, [], [forcedId], 240);
        after.Analogs.ShouldAllBe(a => !a.Excluded);
        world.World.Audit.Records.Select(r => r.Action).ShouldBe([AuditActions.AnalogIncluded, AuditActions.PredictionRecalculated]);
        world.World.Audit.Records[0].Details!["analogIssueId"].ShouldBe(excludedId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Forced_SentEmptyOrNull_ClearsOnlyTheAddedIssues(bool asNull)
    {
        var world = new ForecastWorld();
        var (before, excludedId, _) = await ActedAsync(world);

        var after = await RecalculatedAsync(world, Command(world, before.Id, forced: asNull ? Forced(null) : Forced()));

        ShouldHold(after, [excludedId], [], 240);
        after.Analogs.ShouldAllBe(a => !a.AddedManually);
        // Nobody left them out by accident: there is nothing to report as skipped.
        world.World.Audit.Records.Single().Details!.ContainsKey("skippedForcedIssueIds").ShouldBeFalse();
    }

    [Fact]
    public async Task Estimate_SentAsNull_RemovesOnlyTheEstimate()
    {
        var world = new ForecastWorld();
        var (before, excludedId, forcedId) = await ActedAsync(world);

        var after = await RecalculatedAsync(world, Command(world, before.Id, estimate: Estimate(null)));

        ShouldHold(after, [excludedId], [forcedId], null);
        after.Risk.ShouldBeNull();
    }

    [Fact]
    public async Task EveryPart_SentWithAValue_ReplacesTheStoredOne()
    {
        var world = new ForecastWorld();
        var (before, excludedId, forcedId) = await ActedAsync(world);
        var otherExcluded = before.Analogs.Where(a => !a.Excluded && !a.AddedManually).Select(a => a.IssueId).First();
        var otherForced = world.History.Snapshot.Issues.Select(i => i.Id)
            .Except(before.Analogs.Select(a => a.IssueId)).First();

        var after = await RecalculatedAsync(
            world,
            Command(world, before.Id, Excluded(new ExcludedAnalogInput(otherExcluded, null, null)), Forced(otherForced), Estimate(100)));

        ShouldHold(after, [otherExcluded], [otherForced], 100);
        world.World.Audit.Records.Select(r => r.Action).ShouldBe(
            [AuditActions.AnalogExcluded, AuditActions.AnalogIncluded, AuditActions.AnalogAddedManually, AuditActions.PredictionRecalculated]);
        world.World.Audit.Records[0].Details!["reason"].ShouldBeNull();
        excludedId.ShouldNotBe(otherExcluded);
        forcedId.ShouldNotBe(otherForced);
    }

    [Fact]
    public async Task EverythingSentEmpty_CancelsAllActions_AndTheNumbersOfTheFirstRevisionAreBack()
    {
        var world = new ForecastWorld();
        var created = await CreatedAsync(world);
        var acted = await RecalculatedAsync(
            world,
            Command(world, created.Id, Excluded(new ExcludedAnalogInput(created.Analogs[0].IssueId, "other", "x")), estimate: Estimate(1)));

        var cleared = await RecalculatedAsync(world, Command(world, acted.Id, Excluded(), Forced(), Estimate(null)));

        ShouldHold(cleared, [], [], null);
        (cleared.P15Minutes, cleared.P50Minutes, cleared.P85Minutes).ShouldBe((created.P15Minutes, created.P50Minutes, created.P85Minutes));
        cleared.Analogs.Select(a => a.IssueId).ShouldBe(created.Analogs.Select(a => a.IssueId));
    }

    // ---- notes ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, "mine")]
    [InlineData("another", "another")]
    [InlineData("", null)]
    public async Task Note_OfAnExcludedIssue_IsKeptReplacedOrRemoved(string? sent, string? expected)
    {
        var world = new ForecastWorld();
        var (before, excludedId, _) = await ActedAsync(world);

        var after = await RecalculatedAsync(world, Command(world, before.Id, Excluded(new ExcludedAnalogInput(excludedId, "tooOld", sent))));

        after.UserActions.Excluded.Single().ShouldBe(new UserExclusionDto(excludedId, ExclusionReason.TooOld, expected));
        after.Analogs.Single(a => a.IssueId == excludedId).ExclusionNote.ShouldBe(expected);
    }

    [Fact]
    public async Task Note_OfAnIssueThatWasIncludedAgain_IsGone()
    {
        var world = new ForecastWorld();
        var (before, excludedId, _) = await ActedAsync(world);
        await RecalculatedAsync(world, Command(world, before.Id, Excluded()));

        var after = await RecalculatedAsync(world, Command(world, before.Id, Excluded(new ExcludedAnalogInput(excludedId, "anomaly", null))));

        after.UserActions.Excluded.Single().Note.ShouldBeNull();
    }

    [Fact]
    public async Task Reason_IsTakenAsSent_ALeftOutOneRemovesIt()
    {
        var world = new ForecastWorld();
        var (before, excludedId, _) = await ActedAsync(world);

        var after = await RecalculatedAsync(world, Command(world, before.Id, Excluded(new ExcludedAnalogInput(excludedId, null, null))));

        after.UserActions.Excluded.Single().ShouldBe(new UserExclusionDto(excludedId, null, "mine"));
    }

    // ---- refusals --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ARefusal_KeepsTheActions_AndALaterRecalculationStartsFromThem()
    {
        var world = new ForecastWorld(historySize: 22);
        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, NMin = 20 }, world.World.Time.GetUtcNow());
        var created = await CreatedAsync(world);
        var excluded = created.Analogs.Take(3).Select(a => new ExcludedAnalogInput(a.IssueId, "other", "n")).ToArray();
        var excludedIds = excluded.Select(item => item.IssueId).ToArray();
        var forcedId = created.Analogs[3].IssueId;

        var refused = await RecalculatedAsync(world, Command(world, created.Id, Excluded(excluded), Forced(forcedId), Estimate(250)));

        refused.Status.ShouldBe(ForecastStatus.Abstained);
        refused.Analogs.ShouldBeEmpty();
        ShouldHold(refused, excludedIds, [forcedId], 250);
        world.Predictions.Items.Single().UserActions.Excluded.Select(item => item.IssueId).ShouldBe(excludedIds);

        // Still a refusal: the exclusions are still there.
        var again = await RecalculatedAsync(world, Command(world, created.Id));
        again.Status.ShouldBe(ForecastStatus.Abstained);
        again.Abstain!.AnalogCount.ShouldBe(19);

        // One issue back in: the analogs return with the exclusions that remain, their notes included.
        var ok = await RecalculatedAsync(
            world,
            Command(world, created.Id, Excluded([.. excluded.Take(2).Select(item => item with { Note = null })])));
        ok.Status.ShouldBe(ForecastStatus.Ok);
        ok.Analogs.Where(a => a.Excluded).Select(a => a.IssueId).ShouldBe(excludedIds.Take(2), ignoreOrder: true);
        ok.Analogs.Where(a => a.Excluded).ShouldAllBe(a => a.ExclusionNote == "n");
        ok.Analogs.Single(a => a.IssueId == forcedId).AddedManually.ShouldBeTrue();
        ok.Input.UserEstimateMinutes.ShouldBe(250);
    }

    // ---- stored added issues that cannot count any more -----------------------------------------------------------------

    [Fact]
    public async Task AStoredForcedIssueThatLeftTheHistory_IsSkippedAndForgotten_AndTheAuditSaysSo()
    {
        var world = new ForecastWorld();
        var (before, excludedId, forcedId) = await ActedAsync(world);
        world.SetHistory(world.History.Snapshot.Issues.Where(issue => issue.Id != forcedId), indexVersion: 2);

        var after = await RecalculatedAsync(world, Command(world, before.Id));

        ShouldHold(after, [excludedId], [], 240);
        world.Engine.LastRequest!.Forced.ShouldBeEmpty();
        var summary = world.World.Audit.Records.ShouldHaveSingleItem();
        summary.Action.ShouldBe(AuditActions.PredictionRecalculated);
        summary.Details!["skippedForcedIssueIds"].ShouldBeOfType<Guid[]>().ShouldBe([forcedId]);

        // It stays forgotten, also when the issue comes back.
        world.SetHistory(ForecastWorld.MakeHistory(30), indexVersion: 3);
        (await RecalculatedAsync(world, Command(world, before.Id))).UserActions.Forced.ShouldBeEmpty();
    }

    [Fact]
    public async Task AStoredForcedIssueNowCompletedAfterTheForecast_IsSkippedToo()
    {
        var world = new ForecastWorld();
        var (before, _, forcedId) = await ActedAsync(world);
        world.SetHistory(
            world.History.Snapshot.Issues.Select(issue => issue.Id == forcedId ? issue with { CompletedAt = before.AsOf.AddMinutes(1) } : issue),
            indexVersion: 2);

        var after = await RecalculatedAsync(world, Command(world, before.Id));

        after.UserActions.Forced.ShouldBeEmpty();
        world.World.Audit.Records.Single().Details!["skippedForcedIssueIds"].ShouldBeOfType<Guid[]>().ShouldBe([forcedId]);
    }

    [Fact]
    public async Task TheSameIssue_SentInTheRequest_IsAnError_AndChangesNothing()
    {
        var world = new ForecastWorld();
        var (before, _, forcedId) = await ActedAsync(world);
        world.SetHistory(world.History.Snapshot.Issues.Where(issue => issue.Id != forcedId), indexVersion: 2);

        var result = await world.Recalculate().HandleAsync(Command(world, before.Id, forced: Forced(forcedId)), Ct);

        result.Error!.Code.ShouldBe("validation.failed");
        result.Error.FieldErrors!["forced"].ShouldBe(["not_found"]);
        var stored = world.Predictions.Items.Single();
        stored.Revision.ShouldBe(before.Revision);
        stored.UserActions.Forced.ShouldBe([forcedId]);
        world.World.Audit.Records.ShouldBeEmpty();
    }

    // A stored exclusion is not an unknown id: it stays, whether the client leaves the list out or sends it back.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStoredExclusionOfAnIssueThatLeftTheHistory_IsNotLost(bool sentBack)
    {
        var world = new ForecastWorld();
        var (before, excludedId, _) = await ActedAsync(world);
        world.SetHistory(world.History.Snapshot.Issues.Where(issue => issue.Id != excludedId), indexVersion: 2);

        var after = await RecalculatedAsync(
            world,
            Command(world, before.Id, excluded: sentBack ? Excluded(new ExcludedAnalogInput(excludedId, "anomaly", null)) : default));

        after.UserActions.Excluded.ShouldBe([new UserExclusionDto(excludedId, ExclusionReason.Anomaly, "mine")]);
        world.World.Audit.Records.Select(r => r.Action).ShouldBe([AuditActions.PredictionRecalculated]);
    }
}
