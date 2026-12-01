using System.Text.Json;
using System.Text.Json.Serialization;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Issues;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Domain.Predictions;

namespace Planner.Application.UnitTests.Features;

[Trait("UC", "UC-02")]
public class ForecastTests
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ForecastDto> CreatedAsync(ForecastWorld world, Guid? userId = null, CreateForecastCommand? command = null)
    {
        var result = await world.Create(userId).HandleAsync(command ?? ForecastWorld.NewForecast(world.Project.Id), Ct);
        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        return result.Value;
    }

    // A part that is left out here is left out of the request, so the stored one stays; an empty array is sent and clears it.
    private static RecalculateForecastCommand Recalc(
        ForecastWorld world,
        Guid forecastId,
        ExcludedAnalogInput[]? excluded = null,
        Guid[]? forced = null,
        int? estimate = null)
        => new(
            world.Project.Id,
            forecastId,
            excluded is null ? default : Sent(excluded),
            forced is null ? default : SentForced(forced),
            estimate is null ? default : Optional.Of(estimate));

    private static Optional<IReadOnlyList<ExcludedAnalogInput>?> Sent(params ExcludedAnalogInput[]? excluded)
        => Optional.Of<IReadOnlyList<ExcludedAnalogInput>?>(excluded);

    private static Optional<IReadOnlyList<Guid>?> SentForced(params Guid[]? forced) => Optional.Of<IReadOnlyList<Guid>?>(forced);

    // ---- CreateForecast: access and validation -----------------------------------------------------------------------------

    [Fact]
    public async Task Create_Stranger_IsNotFound_AndNothingRuns()
    {
        var world = new ForecastWorld();

        var result = await world.Create(Guid.NewGuid()).HandleAsync(ForecastWorld.NewForecast(world.Project.Id), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        world.Engine.Calls.ShouldBe(0);
        world.Predictions.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_Developer_MayForecast()
    {
        var world = new ForecastWorld();
        var developer = world.AddMember(ProjectRole.Developer);

        var forecast = await CreatedAsync(world, developer);

        world.Predictions.Items.Single().CreatedByUserId.ShouldBe(developer);
        forecast.Revision.ShouldBe(1);
    }

    public static TheoryData<string, string, Func<CreateForecastCommand, CreateForecastCommand>> InvalidInputs() => new()
    {
        { "title", "required", c => c with { Title = null } },
        { "title", "required", c => c with { Title = "   " } },
        { "title", "too_long", c => c with { Title = new string('a', 301) } },
        { "description", "too_long", c => c with { Description = new string('a', 20_001) } },
        { "issueType", "required", c => c with { IssueType = null } },
        { "issueType", "required", c => c with { IssueType = "  " } },
        { "issueType", "too_long", c => c with { IssueType = new string('a', 101) } },
        { "components", "too_many", c => c with { Components = [.. Enumerable.Range(0, 21).Select(i => $"c{i}")] } },
        { "components", "item_too_long", c => c with { Components = [new string('a', 101)] } },
        { "labels", "too_many", c => c with { Labels = [.. Enumerable.Range(0, 21).Select(i => $"l{i}")] } },
        { "labels", "item_too_long", c => c with { Labels = [new string('a', 101)] } },
        { "userEstimateMinutes", "out_of_range", c => c with { UserEstimateMinutes = 0 } },
        { "userEstimateMinutes", "out_of_range", c => c with { UserEstimateMinutes = 600_001 } },
    };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public async Task CreateValidator_InvalidField_ReportsItsCode(string field, string code, Func<CreateForecastCommand, CreateForecastCommand> break_)
    {
        var command = break_(ForecastWorld.NewForecast(Guid.NewGuid()));

        var result = await new CreateForecastValidator().ValidateAsync(command, Ct);

        result.Errors.ShouldContain(e => JsonNamingPolicy.CamelCase.ConvertName(e.PropertyName) == field && e.ErrorCode == code);
    }

    [Fact]
    public async Task CreateValidator_BoundaryValues_AreValid()
    {
        var command = new CreateForecastCommand(
            Guid.NewGuid(),
            new string('a', 300),
            new string('a', 20_000),
            new string('a', 100),
            [.. Enumerable.Range(0, 20).Select(_ => new string('a', 100))],
            [.. Enumerable.Range(0, 20).Select(_ => new string('b', 100))],
            600_000);

        (await new CreateForecastValidator().ValidateAsync(command, Ct)).IsValid.ShouldBeTrue();
        (await new CreateForecastValidator().ValidateAsync(command with { UserEstimateMinutes = 1 }, Ct)).IsValid.ShouldBeTrue();

        // Only the title and the type are required.
        (await new CreateForecastValidator().ValidateAsync(new CreateForecastCommand(Guid.NewGuid(), "t", null, "story", null, null, null), Ct)).IsValid.ShouldBeTrue();
        (await new CreateForecastValidator().ValidateAsync(new CreateForecastCommand(Guid.NewGuid(), "t", null, null, null, null, null), Ct)).IsValid.ShouldBeFalse();
    }

    // ---- CreateForecast: what it does -------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_NormalizesTheInput()
    {
        var world = new ForecastWorld();
        var command = new CreateForecastCommand(
            world.Project.Id, "  Export reports  ", "  ", " Story ", [" Export ", "api", "EXPORT", ""], ["Excel", "excel", " EXCEL "], 300);

        var forecast = await CreatedAsync(world, command: command);

        forecast.Input.Title.ShouldBe("Export reports");
        forecast.Input.Description.ShouldBeNull();
        forecast.Input.IssueType.ShouldBe("story");
        forecast.Input.Components.ShouldBe(["api", "export"]);
        forecast.Input.Labels.ShouldBe(["excel"]);
        world.Engine.LastRequest!.IssueType.ShouldBe("story");
        world.Engine.LastRequest.Components.Order().ShouldBe(["api", "export"]);
    }

    [Fact]
    public async Task Create_TokensComeFromTheTitleAndTheDescription()
    {
        var world = new ForecastWorld();
        var command = ForecastWorld.NewForecast(world.Project.Id, "Export export report") with { Description = "Report of the Excel file" };

        await CreatedAsync(world, command: command);

        // The words of the title and the description with their repeats: the frequencies of the words matter to the method.
        world.Engine.LastRequest!.Tokens.Order().ShouldBe(["excel", "export", "export", "file", "report", "report"]);
    }

    [Fact]
    public async Task Create_TakesTheMomentFromTheTimeProvider_AndTheParametersFromTheProject()
    {
        var world = new ForecastWorld();
        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, NMin = 25, AnalogsShown = 7 }, world.World.Time.GetUtcNow());
        world.World.Time.Advance(TimeSpan.FromHours(5));

        var forecast = await CreatedAsync(world);

        forecast.AsOf.ShouldBe(world.World.Time.GetUtcNow());
        world.Engine.LastRequest!.AsOf.ShouldBe(world.World.Time.GetUtcNow());
        world.Engine.LastParameters!.NMin.ShouldBe(25);
        world.Engine.LastParameters.AnalogsShown.ShouldBe(7);
        world.Predictions.Items.Single().Parameters.NMin.ShouldBe(25);
        forecast.Analogs.Count.ShouldBe(7);
    }

    [Fact]
    public async Task Create_RunsTheEngineExactlyOnce_AndSavesTheForecast()
    {
        var world = new ForecastWorld();

        var forecast = await CreatedAsync(world);

        world.Engine.Calls.ShouldBe(1);
        world.History.Calls.ShouldBe(1);
        var stored = world.Predictions.Items.Single();
        stored.Id.ShouldBe(forecast.Id);
        stored.ProjectId.ShouldBe(world.Project.Id);
        forecast.Status.ShouldBe(ForecastStatus.Ok);
        forecast.Model.ShouldBe(new ForecastModelDto("cluster", "cluster-1.0"));
        forecast.Source.ShouldBe(ForecastSource.Cluster);
        forecast.TextMode.ShouldBe(new ForecastTextModeDto(TextMode.Words, TextMode.Words, null));
        forecast.Cluster!.Size.ShouldBe(30);
        forecast.AnalogCount.ShouldBe(30);
        forecast.NominalCoverage.ShouldBe(0.7);
        forecast.Abstain.ShouldBeNull();
    }

    [Fact]
    public async Task Create_NoHistory_IsASuccessfulRefusal()
    {
        var world = new ForecastWorld();
        world.SetHistory([]);

        var forecast = await CreatedAsync(world);

        forecast.Status.ShouldBe(ForecastStatus.Abstained);
        forecast.Abstain!.Reason.ShouldBe(AbstainReason.NoHistory);
        forecast.Abstain.Nearest.ShouldBeEmpty();
        forecast.Analogs.ShouldBeEmpty();
        forecast.P50Minutes.ShouldBeNull();
        forecast.Source.ShouldBeNull();
        world.Predictions.Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Create_TooFewIssues_RefusesWithTheNearestAndTheRequiredCount()
    {
        var world = new ForecastWorld(historySize: 12);
        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, NMin = 20 }, world.World.Time.GetUtcNow());

        var forecast = await CreatedAsync(world);

        forecast.Status.ShouldBe(ForecastStatus.Abstained);
        forecast.Abstain!.Reason.ShouldBe(AbstainReason.TooFewIssues);
        forecast.Abstain.AnalogCount.ShouldBe(12);
        forecast.Abstain.RequiredIssueCount.ShouldBe(20);
        forecast.Abstain.Nearest.Count.ShouldBe(5);
        forecast.Abstain.Nearest.Select(n => n.Rank).ShouldBe([1, 2, 3, 4, 5]);
        forecast.Abstain.Nearest.ShouldAllBe(n => n.Key.StartsWith("P-", StringComparison.Ordinal) && n.Url.Length > 0);
        forecast.Analogs.ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_RecordsTheOutcomeInTheAuditLog_AndNeverTheText()
    {
        var world = new ForecastWorld();
        var command = ForecastWorld.NewForecast(world.Project.Id, "A very private title") with { Description = "A private description" };

        var forecast = await CreatedAsync(world, command: command);

        var record = world.World.Audit.Records.Single();
        record.Action.ShouldBe(AuditActions.PredictionCreated);
        record.TargetType.ShouldBe("prediction");
        record.TargetId.ShouldBe(forecast.Id.ToString());
        record.ProjectId.ShouldBe(world.Project.Id);
        record.Details!["status"].ShouldBe("ok");
        record.Details["engine"].ShouldBe("cluster");
        record.Details["p50Minutes"].ShouldBe(forecast.P50Minutes);
        JsonSerializer.Serialize(record).ShouldNotContain("private");
    }

    [Fact]
    public async Task Create_RefusalAudit_NamesTheReason()
    {
        var world = new ForecastWorld();
        world.SetHistory([]);

        await CreatedAsync(world);

        world.World.Audit.Records.Single().Details!["abstainReason"].ShouldBe("noHistory");
    }

    // ---- RecalculateForecast ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Recalculate_OnlyTheAuthorMay_TeamLeadIncluded()
    {
        var world = new ForecastWorld();
        var developer = world.AddMember(ProjectRole.Developer);
        var other = world.AddMember(ProjectRole.Developer);
        var forecast = await CreatedAsync(world, developer);

        foreach (var user in new[] { world.TeamLead, other })
        {
            var result = await world.Recalculate(user).HandleAsync(Recalc(world, forecast.Id), Ct);

            result.Error!.Code.ShouldBe("forecast.not_found");
            result.Error.Type.ShouldBe(ErrorType.NotFound);
        }

        world.Predictions.Items.Single().Revision.ShouldBe(1);
    }

    [Fact]
    public async Task Recalculate_Stranger_IsProjectNotFound()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);

        var result = await world.Recalculate(Guid.NewGuid()).HandleAsync(Recalc(world, forecast.Id), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
    }

    [Fact]
    public async Task Recalculate_UnknownForcedIssue_IsNotFound()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);

        var result = await world.Recalculate().HandleAsync(Recalc(world, forecast.Id, forced: [Guid.NewGuid()]), Ct);

        result.Error!.Code.ShouldBe("validation.failed");
        result.Error.FieldErrors!["forced"].ShouldBe(["not_found"]);
        world.Predictions.Items.Single().Revision.ShouldBe(1);
    }

    [Fact]
    public async Task Recalculate_ForcedIssueCompletedAfterTheForecast_IsRejected()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var later = ForecastWorld.MakeHistory(1)[0] with
        {
            Id = Guid.NewGuid(),
            Key = "P-LATE",
            CompletedAt = forecast.AsOf.AddMinutes(1),
        };
        world.SetHistory([.. world.History.Snapshot.Issues, later]);

        var result = await world.Recalculate().HandleAsync(Recalc(world, forecast.Id, forced: [later.Id]), Ct);

        result.Error!.FieldErrors!["forced"].ShouldBe(["completed_after_as_of"]);
    }

    [Fact]
    public async Task Recalculate_UnknownExcludedIssues_AreIgnoredSilently()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var ghost = Guid.NewGuid();

        var result = await world.Recalculate().HandleAsync(
            Recalc(world, forecast.Id, excluded: [new ExcludedAnalogInput(ghost, "anomaly", null)]),
            Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.Revision.ShouldBe(2);
        result.Value.Analogs.ShouldAllBe(a => !a.Excluded);
        world.World.Audit.Records.Select(r => r.Action).ShouldBe([AuditActions.PredictionCreated, AuditActions.PredictionRecalculated]);
    }

    [Fact]
    public async Task Recalculate_UsesTheStoredParameters_AndTheStoredMoment()
    {
        var world = new ForecastWorld();
        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, NMin = 5, AnalogsShown = 6 }, world.World.Time.GetUtcNow());
        var forecast = await CreatedAsync(world);

        // The team lead changes the parameters afterwards, and time passes.
        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, NMin = 500, AnalogsShown = 20 }, world.World.Time.GetUtcNow());
        world.World.Time.Advance(TimeSpan.FromDays(3));

        var result = await world.Recalculate().HandleAsync(Recalc(world, forecast.Id), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        world.Engine.LastParameters!.NMin.ShouldBe(5);
        world.Engine.LastParameters.AnalogsShown.ShouldBe(6);
        world.Engine.LastRequest!.AsOf.ShouldBe(forecast.AsOf);
        result.Value.AsOf.ShouldBe(forecast.AsOf);
        result.Value.Analogs.Count(a => !a.Excluded).ShouldBe(6);
        result.Value.UpdatedAt.ShouldBeGreaterThan(forecast.UpdatedAt);
        result.Value.CreatedAt.ShouldBe(forecast.CreatedAt);
    }

    [Fact]
    public async Task Recalculate_ExcludingAnAnalog_ShowsPreviousNumbers_AndReplacesTheAnalogRows()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var first = forecast.Analogs[0];

        var result = await world.Recalculate().HandleAsync(
            Recalc(world, forecast.Id, excluded: [new ExcludedAnalogInput(first.IssueId, "anomaly", "private note")], estimate: 240),
            Ct);

        var revised = result.Value;
        revised.Revision.ShouldBe(2);
        revised.Previous!.Revision.ShouldBe(1);
        revised.Previous.P50Minutes.ShouldBe(forecast.P50Minutes);
        revised.Previous.RiskLevel.ShouldBe(forecast.Risk!.Level);
        revised.Input.UserEstimateMinutes.ShouldBe(240);

        var excluded = revised.Analogs.Single(a => a.IssueId == first.IssueId);
        excluded.Excluded.ShouldBeTrue();
        excluded.ExclusionReason.ShouldBe(ExclusionReason.Anomaly);
        excluded.ExclusionNote.ShouldBe("private note");
        revised.AnalogCount.ShouldBe(forecast.AnalogCount - 1);
        revised.Analogs.Count.ShouldBe(11);

        world.Predictions.Replacements.ShouldHaveSingleItem().Count.ShouldBe(11);
    }

    [Fact]
    public async Task Recalculate_AcceptsTheCamelCaseSpellingOfAReason()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var ids = forecast.Analogs.Take(2).Select(a => a.IssueId).ToArray();

        var result = await world.Recalculate().HandleAsync(
            Recalc(world, forecast.Id, excluded: [new ExcludedAnalogInput(ids[0], "otherTechnology", null), new ExcludedAnalogInput(ids[1], "tooOld", null)]),
            Ct);

        result.Value.Analogs.Single(a => a.IssueId == ids[0]).ExclusionReason.ShouldBe(ExclusionReason.OtherTechnology);
        result.Value.Analogs.Single(a => a.IssueId == ids[1]).ExclusionReason.ShouldBe(ExclusionReason.TooOld);
    }

    [Fact]
    public async Task RecalculateValidator_ChecksEveryListAndField()
    {
        var id = Guid.NewGuid();
        var validator = new RecalculateForecastValidator();
        var field = (RecalculateForecastCommand command) => validator.Validate(command).Errors.Select(e => (JsonNamingPolicy.CamelCase.ConvertName(e.PropertyName), e.ErrorCode)).ToArray();
        var ok = new RecalculateForecastCommand(Guid.NewGuid(), Guid.NewGuid());

        field(ok).ShouldBeEmpty();
        field(ok with { Excluded = Sent([.. Enumerable.Range(0, 201).Select(_ => new ExcludedAnalogInput(Guid.NewGuid(), null, null))]) }).ShouldContain(("excluded", "too_many"));
        field(ok with { Excluded = Sent(new ExcludedAnalogInput(id, null, null), new ExcludedAnalogInput(id, null, null)) }).ShouldContain(("excluded", "duplicate"));
        field(ok with { Excluded = Sent(new ExcludedAnalogInput(id, "nonsense", null)) }).ShouldContain(("excluded", "invalid"));
        field(ok with { Excluded = Sent(new ExcludedAnalogInput(id, "other_technology", null)) }).ShouldContain(("excluded", "invalid"));
        field(ok with { Excluded = Sent(new ExcludedAnalogInput(id, "too_old", null)) }).ShouldContain(("excluded", "invalid"));
        field(ok with { Excluded = Sent(new ExcludedAnalogInput(id, "TooOld", null)) }).ShouldContain(("excluded", "invalid"));
        field(ok with { Excluded = Sent(new ExcludedAnalogInput(id, "otherTechnology", null)) }).ShouldBeEmpty();
        field(ok with { Excluded = Sent(new ExcludedAnalogInput(id, "other", new string('n', 501))) }).ShouldContain(("excluded", "too_long"));
        field(ok with { Excluded = Sent(new ExcludedAnalogInput(id, "other", new string('n', 500))) }).ShouldBeEmpty();
        field(ok with { Forced = SentForced(id, id) }).ShouldContain(("forced", "duplicate"));
        field(ok with { Forced = SentForced([.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())]) }).ShouldContain(("forced", "too_many"));
        field(ok with { UserEstimateMinutes = Optional.Of<int?>(0) }).ShouldContain(("userEstimateMinutes", "out_of_range"));
        field(ok with { UserEstimateMinutes = Optional.Of<int?>(600_001) }).ShouldContain(("userEstimateMinutes", "out_of_range"));

        // Sent as null (or empty) clears the part, and that is allowed.
        field(ok with { Excluded = Sent(null), Forced = SentForced(null), UserEstimateMinutes = Optional.Of<int?>(null) }).ShouldBeEmpty();
        field(ok with { Excluded = Sent(), Forced = SentForced(), UserEstimateMinutes = Optional.Of<int?>(1) }).ShouldBeEmpty();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Recalculate_AuditsEachAction_AndNeverTheNote()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var ids = forecast.Analogs.Take(3).Select(a => a.IssueId).ToArray();
        world.World.Audit.Records.Clear();

        // Exclude one, add an issue of the user's own.
        var outsider = world.History.Snapshot.Issues.Select(i => i.Id).Except(forecast.Analogs.Select(a => a.IssueId)).First();
        await world.Recalculate().HandleAsync(
            Recalc(
                world,
                forecast.Id,
                excluded: [new ExcludedAnalogInput(ids[0], "tooOld", "secret note")],
                forced: [outsider]),
            Ct);

        var records = world.World.Audit.Records;
        records.Select(r => r.Action).ShouldBe(
            [AuditActions.AnalogExcluded, AuditActions.AnalogAddedManually, AuditActions.PredictionRecalculated]);
        records.ShouldAllBe(r => r.TargetType == "prediction" && r.TargetId == forecast.Id.ToString());
        records[0].Details!["analogIssueId"].ShouldBe(ids[0]);
        records[0].Details!["reason"].ShouldBe("tooOld");
        records[1].Details!["analogIssueId"].ShouldBe(outsider);

        var summary = records[2].Details!;
        summary["revision"].ShouldBe(2);
        ((Dictionary<string, object?>)summary["before"]!)["p50Minutes"].ShouldBe(forecast.P50Minutes);
        ((Dictionary<string, object?>)summary["after"]!).ContainsKey("p50Minutes").ShouldBeTrue();
        JsonSerializer.Serialize(records).ShouldNotContain("secret");
    }

    [Fact]
    public async Task Recalculate_CancellingAnExclusion_AuditsItAsIncluded()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        var id = forecast.Analogs[0].IssueId;
        await world.Recalculate().HandleAsync(
            Recalc(world, forecast.Id, excluded: [new ExcludedAnalogInput(id, null, null)]), Ct);
        world.World.Audit.Records.Clear();

        var result = await world.Recalculate().HandleAsync(Recalc(world, forecast.Id, excluded: []), Ct);

        world.World.Audit.Records.Select(r => r.Action).ShouldBe(
            [AuditActions.AnalogIncluded, AuditActions.PredictionRecalculated]);
        result.Value.Revision.ShouldBe(3);
        result.Value.Analogs.ShouldAllBe(a => !a.Excluded);
    }

    [Fact]
    public async Task Recalculate_WithoutChanges_IsStillANewRevision_WithOnlyTheSummaryRecord()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);
        world.World.Audit.Records.Clear();

        var result = await world.Recalculate().HandleAsync(Recalc(world, forecast.Id, estimate: 300), Ct);

        result.Value.Revision.ShouldBe(2);
        result.Value.P50Minutes.ShouldBe(forecast.P50Minutes);
        world.World.Audit.Records.Select(r => r.Action).ShouldBe([AuditActions.PredictionRecalculated]);
    }

    [Fact]
    public async Task Recalculate_NeverWritesMoreThanFiftyAuditRecords()
    {
        var world = new ForecastWorld(historySize: 100);
        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, NMin = 5, AnalogsShown = 50 }, world.World.Time.GetUtcNow());
        var forecast = await CreatedAsync(world);
        world.World.Audit.Records.Clear();

        await world.Recalculate().HandleAsync(
            Recalc(world, forecast.Id, excluded: [.. forecast.Analogs.Take(60).Select(a => new ExcludedAnalogInput(a.IssueId, null, null))]), Ct);

        world.World.Audit.Records.Count.ShouldBe(RecalculateForecastHandler.MaxAuditRecords);
        world.World.Audit.Records[^1].Action.ShouldBe(AuditActions.PredictionRecalculated);
    }

    [Fact]
    public async Task Recalculate_LosingTheRaceForTheToken_IsAForecastConflict()
    {
        var world = new ForecastWorld();
        var forecast = await CreatedAsync(world);

        var result = await world.Recalculate(unitOfWork: new ConflictingUnitOfWork()).HandleAsync(Recalc(world, forecast.Id), Ct);

        result.Error!.Code.ShouldBe("forecast.concurrent_update");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
    }

    [Fact]
    public async Task Recalculate_ExcludingTooMuch_EndsInARefusal_AndKeepsTheNearestIssues()
    {
        var world = new ForecastWorld(historySize: 22);
        world.Project.ChangeForecastParameters(ForecastParameters.Default with { NCl = 1000, NMin = 20 }, world.World.Time.GetUtcNow());
        var forecast = await CreatedAsync(world);
        var excluded = world.History.Snapshot.Issues.Take(5).Select(i => new ExcludedAnalogInput(i.Id, null, null)).ToArray();

        var result = await world.Recalculate().HandleAsync(Recalc(world, forecast.Id, excluded: excluded), Ct);

        result.Value.Status.ShouldBe(ForecastStatus.Abstained);
        result.Value.Abstain!.AnalogCount.ShouldBe(17);
        result.Value.Abstain.Nearest.Count.ShouldBe(5);
        result.Value.Previous!.P50Minutes.ShouldBe(forecast.P50Minutes);
    }

    // ---- Get, list ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Get_ReturnsTheSameJsonAsCreate_AndAsRecalculate()
    {
        var world = new ForecastWorld();
        var created = await CreatedAsync(world);

        var got = await world.Get().HandleAsync(new GetForecastQuery(world.Project.Id, created.Id), Ct);
        JsonSerializer.Serialize(got.Value, Json).ShouldBe(JsonSerializer.Serialize(created, Json));

        var recalculated = await world.Recalculate().HandleAsync(
            Recalc(world, created.Id, excluded: [new ExcludedAnalogInput(created.Analogs[0].IssueId, "anomaly", null)]), Ct);
        var again = await world.Get().HandleAsync(new GetForecastQuery(world.Project.Id, created.Id), Ct);
        JsonSerializer.Serialize(again.Value, Json).ShouldBe(JsonSerializer.Serialize(recalculated.Value, Json));
    }

    [Fact]
    public async Task Get_SomebodyElsesForecast_IsNotFound_EvenForTheTeamLead()
    {
        var world = new ForecastWorld();
        var developer = world.AddMember(ProjectRole.Developer);
        var created = await CreatedAsync(world, developer);

        var teamLead = await world.Get(world.TeamLead).HandleAsync(new GetForecastQuery(world.Project.Id, created.Id), Ct);
        var stranger = await world.Get(Guid.NewGuid()).HandleAsync(new GetForecastQuery(world.Project.Id, created.Id), Ct);

        teamLead.Error!.Code.ShouldBe("forecast.not_found");
        stranger.Error!.Code.ShouldBe("project.not_found");
    }

    [Fact]
    public async Task List_ShowsOnlyOwnForecasts_NewestFirst_WithPaging()
    {
        var world = new ForecastWorld();
        var developer = world.AddMember(ProjectRole.Developer);
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            world.World.Time.Advance(TimeSpan.FromMinutes(1));
            ids.Add((await CreatedAsync(world, developer, ForecastWorld.NewForecast(world.Project.Id, $"Mine {i}"))).Id);
        }

        await CreatedAsync(world, world.TeamLead, ForecastWorld.NewForecast(world.Project.Id, "Not yours"));

        var first = await world.List(developer).HandleAsync(new ListForecastsQuery(world.Project.Id, 1, 2), Ct);
        var second = await world.List(developer).HandleAsync(new ListForecastsQuery(world.Project.Id, 2, 2), Ct);

        first.Value.TotalCount.ShouldBe(3);
        first.Value.Items.Select(i => i.Id).ShouldBe([ids[2], ids[1]]);
        second.Value.Items.Select(i => i.Id).ShouldBe([ids[0]]);
        first.Value.Items.ShouldAllBe(i => i.Title.StartsWith("Mine", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task ListValidator_PagingOutOfRange_IsRejected(int page, int pageSize)
        => (await new ListForecastsValidator().ValidateAsync(new ListForecastsQuery(Guid.NewGuid(), page, pageSize), Ct)).IsValid.ShouldBeFalse();

    // ---- Search, issue details --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(null, "required")]
    [InlineData("a", "too_short")]
    [InlineData(" a ", "too_short")]
    public async Task SearchValidator_BadQuery_ReportsItsCode(string? q, string code)
    {
        var result = await new SearchIssuesValidator().ValidateAsync(new SearchIssuesQuery(Guid.NewGuid(), q, null), Ct);

        result.Errors.ShouldContain(e => e.PropertyName == "Q" && e.ErrorCode == code);
    }

    [Fact]
    public async Task SearchValidator_LongQueryAndLimits()
    {
        var validator = new SearchIssuesValidator();

        (await validator.ValidateAsync(new SearchIssuesQuery(Guid.NewGuid(), new string('a', 101), null), Ct)).Errors.ShouldContain(e => e.ErrorCode == "too_long");
        (await validator.ValidateAsync(new SearchIssuesQuery(Guid.NewGuid(), new string('a', 100), 20), Ct)).IsValid.ShouldBeTrue();
        (await validator.ValidateAsync(new SearchIssuesQuery(Guid.NewGuid(), "ab", 1), Ct)).IsValid.ShouldBeTrue();
        (await validator.ValidateAsync(new SearchIssuesQuery(Guid.NewGuid(), "ab", 0), Ct)).Errors.ShouldContain(e => e.PropertyName == "Limit" && e.ErrorCode == "out_of_range");
        (await validator.ValidateAsync(new SearchIssuesQuery(Guid.NewGuid(), "ab", 21), Ct)).Errors.ShouldContain(e => e.PropertyName == "Limit" && e.ErrorCode == "out_of_range");
    }

    [Fact]
    public async Task Search_PassesTheTrimmedTextAndTheDefaultLimit_ToTheQuery()
    {
        var world = new ForecastWorld();

        await world.Search().HandleAsync(new SearchIssuesQuery(world.Project.Id, "  DEMO-1 ", null), Ct);
        world.Issues.LastQuery.ShouldBe("DEMO-1");
        world.Issues.LastLimit.ShouldBe(10);

        await world.Search().HandleAsync(new SearchIssuesQuery(world.Project.Id, "100%_\\", 3), Ct);
        world.Issues.LastQuery.ShouldBe("100%_\\"); // escaping is the business of the query (see the infrastructure tests)
        world.Issues.LastLimit.ShouldBe(3);
    }

    [Fact]
    public async Task Search_Stranger_IsNotFound()
    {
        var world = new ForecastWorld();

        var result = await world.Search(Guid.NewGuid()).HandleAsync(new SearchIssuesQuery(world.Project.Id, "ab", null), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        world.Issues.LastQuery.ShouldBeNull();
    }

    [Fact]
    public async Task GetIssue_UnusableOrForeignIssue_IsIssueNotFound()
    {
        var world = new ForecastWorld();
        var usable = world.History.Snapshot.Issues[0].Id;
        var unusable = world.History.Snapshot.Issues[1].Id;
        world.Issues.Unusable.Add(unusable);

        (await world.GetIssue().HandleAsync(new GetIssueQuery(world.Project.Id, usable), Ct)).IsSuccess.ShouldBeTrue();
        (await world.GetIssue().HandleAsync(new GetIssueQuery(world.Project.Id, unusable), Ct)).Error!.Code.ShouldBe("issue.not_found");
        (await world.GetIssue().HandleAsync(new GetIssueQuery(world.Project.Id, Guid.NewGuid()), Ct)).Error!.Code.ShouldBe("issue.not_found");
        (await world.GetIssue(Guid.NewGuid()).HandleAsync(new GetIssueQuery(world.Project.Id, usable), Ct)).Error!.Code.ShouldBe("project.not_found");
    }
}
