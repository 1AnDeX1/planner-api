using System.Text.Json;
using Planner.Application.Common;
using Planner.Application.Features.Audit;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.SprintPlans;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Auditing;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Domain.Sprints;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 16: the use cases of the sprint plans, over forecasts made by the real engine.</summary>
[Trait("Plan", "16")]
[Trait("UC", "UC-11")]
public class SprintPlanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class SprintWorld
    {
        public SprintWorld()
        {
            Forecasts = new ForecastWorld();
            Plans = new InMemorySprintPlanRepository();
            Queries = new FakeSprintPlanQueries(Forecasts.Predictions, Plans);
        }

        public ForecastWorld Forecasts { get; }

        public InMemorySprintPlanRepository Plans { get; }

        public FakeSprintPlanQueries Queries { get; }

        public Guid ProjectId => Forecasts.Project.Id;

        public RecordingAuditLog Audit => Forecasts.World.Audit;

        private FakeProjectAccess Access(Guid? userId)
            => new(new FakeCurrentUser(userId ?? Forecasts.TeamLead), Forecasts.World.Projects);

        public async Task<Guid> ForecastAsync(Guid? userId = null, int? estimate = 300, string type = " Story ")
        {
            var command = ForecastWorld.NewForecast(ProjectId) with { UserEstimateMinutes = estimate, IssueType = type };
            var result = await Forecasts.Create(userId).HandleAsync(command, Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            return result.Value.Id;
        }

        public CreateSprintPlanCommand NewPlan(params Guid[] ids) => new(ProjectId, "Sprint 12", 2_000, null, 2_000, ids);

        public CreateSprintPlanHandler Create(Guid? userId = null)
            => new(Access(userId), Plans, Queries, Audit, Forecasts.World.Time);

        public UpdateSprintPlanHandler Update(Guid? userId = null)
            => new(Access(userId), Plans, Queries, Audit, Forecasts.World.Time);

        public RecomputeSprintPlanHandler Recompute(Guid? userId = null)
            => new(Access(userId), Plans, Queries, Audit, Forecasts.World.Time);

        public DeleteSprintPlanHandler Delete(Guid? userId = null) => new(Access(userId), Plans, Audit);

        public GetSprintPlanHandler Get(Guid? userId = null) => new(Access(userId), Plans, Queries);

        public ListSprintPlansHandler List(Guid? userId = null) => new(Access(userId), Queries);

        public PreviewSprintPlanHandler Preview(Guid? userId = null) => new(Access(userId), Queries);

        public async Task<SprintPlanDto> CreatedAsync(params Guid[] ids)
        {
            var result = await Create().HandleAsync(NewPlan(ids), Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
            return result.Value;
        }

        public async Task RecalculateAsync(Guid forecastId, int? estimate, params Guid[] excluded)
        {
            var result = await Forecasts.Recalculate().HandleAsync(
                new RecalculateForecastCommand(
                    ProjectId,
                    forecastId,
                    Excluded: Optional.Of<IReadOnlyList<ExcludedAnalogInput>?>([.. excluded.Select(id => new ExcludedAnalogInput(id, null, null))]),
                    UserEstimateMinutes: Optional.Of(estimate)),
                Ct);
            result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        }
    }

    private static string Text<T>(T value) => JsonSerializer.Serialize(value);

    // ---- create ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_CalculatesAtOnce_SavesThePlan_WithTheDefaults()
    {
        var world = new SprintWorld();
        var first = await world.ForecastAsync(estimate: 100);
        var second = await world.ForecastAsync(estimate: null);

        var result = await world.Create().HandleAsync(new CreateSprintPlanCommand(world.ProjectId, "  Sprint 12  ", 2_000, null, null, [first, second]), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        var plan = result.Value;
        plan.Name.ShouldBe("Sprint 12");
        plan.Confidence.ShouldBe(0.85);
        plan.Iterations.ShouldBe(10_000);
        plan.CapacityMinutes.ShouldBe(2_000);
        plan.ForecastIds.ShouldBe([first, second]);
        plan.IsStale.ShouldBeFalse();
        plan.Result.Items.Select(item => item.ForecastId).ShouldBe([first, second]);
        plan.Result.Excluded.ShouldBeEmpty();
        plan.Result.HumanEstimateSumMinutes.ShouldBe(100);
        plan.Result.ItemsWithHumanEstimate.ShouldBe(1);
        plan.Result.PFitPrefix.Count.ShouldBe(2);
        world.Plans.Items.ShouldHaveSingleItem().Id.ShouldBe(plan.Id);
    }

    [Fact]
    public async Task APlanOfOneForecast_HasExactlyItsRange()
    {
        var world = new SprintWorld();
        var id = await world.ForecastAsync();
        var forecast = world.Forecasts.Predictions.Items.Single();

        var plan = await world.CreatedAsync(id);

        (plan.Result.P15Minutes, plan.Result.P50Minutes, plan.Result.P85Minutes)
            .ShouldBe((forecast.P15Minutes!.Value, forecast.P50Minutes!.Value, forecast.P85Minutes!.Value));
    }

    [Fact]
    public async Task TheAuditLog_GetsTheNumberOfTasks_AndNeverTheName()
    {
        var world = new SprintWorld();
        var id = await world.ForecastAsync();
        var before = world.Audit.Records.Count;

        var plan = await world.CreatedAsync(id);
        (await world.Update().HandleAsync(new UpdateSprintPlanCommand(world.ProjectId, plan.Id, "Secret name", 100, null, 2_000, [id]), Ct)).IsSuccess.ShouldBeTrue();
        (await world.Recompute().HandleAsync(new RecomputeSprintPlanCommand(world.ProjectId, plan.Id), Ct)).IsSuccess.ShouldBeTrue();
        (await world.Delete().HandleAsync(new DeleteSprintPlanCommand(world.ProjectId, plan.Id), Ct)).IsSuccess.ShouldBeTrue();

        var records = world.Audit.Records.Skip(before).ToList();
        records.Select(record => record.Action).ShouldBe(
            [AuditActions.SprintPlanCreated, AuditActions.SprintPlanUpdated, AuditActions.SprintPlanUpdated, AuditActions.SprintPlanDeleted]);
        records.ShouldAllBe(record => record.ProjectId == world.ProjectId && record.TargetType == "sprint_plan" && record.TargetId == plan.Id.ToString());
        records.ShouldAllBe(record => record.Details!.Count == 1 && record.Details.ContainsKey("itemCount"));
        Text(records).ShouldNotContain("Secret name");
        Text(records).ShouldNotContain("Sprint 12");

        // None of them is for the eyes of a team lead.
        AuditVisibility.ProjectActions.ShouldNotContain(action => action.StartsWith("sprint_plan.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ANameOfYourOwnPlan_IsTaken_ButNotThatOfSomebodyElse()
    {
        var world = new SprintWorld();
        var developer = world.Forecasts.AddMember(ProjectRole.Developer);
        var mine = await world.ForecastAsync();
        var theirs = await world.ForecastAsync(developer);
        await world.CreatedAsync(mine);

        var again = await world.Create().HandleAsync(world.NewPlan(mine), Ct);
        var other = await world.Create(developer).HandleAsync(world.NewPlan(theirs), Ct);

        again.Error!.Code.ShouldBe("sprint_plan.name_taken");
        again.Error.Type.ShouldBe(ErrorType.Conflict);
        other.IsSuccess.ShouldBeTrue(other.Error?.Code);
    }

    [Theory]
    [InlineData(null, "required")]
    [InlineData(0, "out_of_range")]
    [InlineData(-5, "out_of_range")]
    public async Task AMissingOrNonPositiveCapacity_HasItsOwnCode(int? capacity, string fieldCode)
    {
        var world = new SprintWorld();
        var id = await world.ForecastAsync();
        var command = world.NewPlan(id) with { CapacityMinutes = capacity };

        var created = await world.Create().HandleAsync(command, Ct);
        var previewed = await world.Preview().HandleAsync(new PreviewSprintPlanQuery(world.ProjectId, capacity, null, null, [id]), Ct);

        foreach (var error in new[] { created.Error!, previewed.Error! })
        {
            error.Code.ShouldBe("sprint_plan.invalid_capacity");
            error.Type.ShouldBe(ErrorType.Validation);
            error.FieldErrors!["capacityMinutes"].ShouldBe([fieldCode]);
        }

        world.Plans.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task MoreThan50Tasks_HaveTheirOwnCode()
    {
        var world = new SprintWorld();
        var ids = Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()).ToArray();

        var result = await world.Create().HandleAsync(world.NewPlan(ids), Ct);

        result.Error!.Code.ShouldBe("sprint_plan.too_many_items");
        result.Error.Type.ShouldBe(ErrorType.Validation);
        result.Error.FieldErrors!["forecastIds"].ShouldBe(["too_many"]);
    }

    [Fact]
    public async Task AForecastOfSomebodyElse_OrOfNoProject_IsNotFound_AndNothingIsSaved()
    {
        var world = new SprintWorld();
        var developer = world.Forecasts.AddMember(ProjectRole.Developer);
        var mine = await world.ForecastAsync();
        var theirs = await world.ForecastAsync(developer);

        foreach (var ids in new[] { new[] { mine, theirs }, new[] { Guid.NewGuid() } })
        {
            var result = await world.Create().HandleAsync(world.NewPlan(ids), Ct);

            result.Error!.Code.ShouldBe("forecast.not_found");
        }

        world.Plans.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task APlanOfRefusalsAndOldForecastsOnly_IsRefused_WithTheReasons()
    {
        var world = new SprintWorld();
        var refused = await world.ForecastAsync(type: "bug");
        var old = await world.ForecastAsync();
        world.Queries.WithoutSample.Add(old);

        var result = await world.Create().HandleAsync(world.NewPlan(refused, old), Ct);

        result.Error!.Code.ShouldBe("sprint_plan.no_forecastable_items");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        var excluded = (IReadOnlyList<SprintExcludedDto>)result.Error.Extensions!["excluded"]!;
        excluded.ShouldBe(
        [
            new SprintExcludedDto(refused, 1, SprintExclusionReason.Refused, AbstainReason.NoHistory),
            new SprintExcludedDto(old, 2, SprintExclusionReason.SampleUnavailable, null),
        ]);
        world.Plans.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task AForecastWithoutASample_IsExcluded_AndWorksAfterItIsCalculatedAgain()
    {
        var world = new SprintWorld();
        var first = await world.ForecastAsync();
        var old = await world.ForecastAsync();
        world.Queries.WithoutSample.Add(old);
        var plan = await world.CreatedAsync(first, old);
        plan.Result.Excluded.ShouldHaveSingleItem().Reason.ShouldBe(SprintExclusionReason.SampleUnavailable);

        // The recalculation of the forecast saves its sample (in the database: the column is no longer null).
        world.Queries.WithoutSample.Remove(old);
        (await world.Get().HandleAsync(new GetSprintPlanQuery(world.ProjectId, plan.Id), Ct)).Value.IsStale.ShouldBeTrue();

        var recomputed = (await world.Recompute().HandleAsync(new RecomputeSprintPlanCommand(world.ProjectId, plan.Id), Ct)).Value;

        recomputed.Result.Excluded.ShouldBeEmpty();
        recomputed.Result.Items.Count.ShouldBe(2);
        recomputed.IsStale.ShouldBeFalse();
    }

    // ---- stale -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task APlanIsStale_AfterAnExclusionOfAnAnalog_OrAChangeOfTheEstimate()
    {
        var world = new SprintWorld();
        var first = await world.ForecastAsync(estimate: 300);
        var second = await world.ForecastAsync(estimate: 300);
        var plan = await world.CreatedAsync(first, second);
        var query = new GetSprintPlanQuery(world.ProjectId, plan.Id);

        // Calculating a forecast again without any change leaves the plan as it is.
        await world.RecalculateAsync(first, 300);
        (await world.Get().HandleAsync(query, Ct)).Value.IsStale.ShouldBeFalse();

        await world.RecalculateAsync(first, 301);
        var stale = (await world.Get().HandleAsync(query, Ct)).Value;
        stale.IsStale.ShouldBeTrue();
        Text(stale.Result).ShouldBe(Text(plan.Result), "the stored result does not change by itself");
        (await world.List().HandleAsync(new ListSprintPlansQuery(world.ProjectId, 1, 20), Ct)).Value.Items.Single().IsStale.ShouldBeTrue();

        (await world.Recompute().HandleAsync(new RecomputeSprintPlanCommand(world.ProjectId, plan.Id), Ct)).Value.IsStale.ShouldBeFalse();
        (await world.List().HandleAsync(new ListSprintPlansQuery(world.ProjectId, 1, 20), Ct)).Value.Items.Single().IsStale.ShouldBeFalse();

        var analog = world.Forecasts.Predictions.Items.Single(p => p.Id == second).Analogs.OrderBy(row => row.Rank).First().AnalogIssueId;
        await world.RecalculateAsync(second, 300, analog);

        (await world.Get().HandleAsync(query, Ct)).Value.IsStale.ShouldBeTrue();
    }

    // ---- update, recompute, delete ----------------------------------------------------------------------------------

    [Fact]
    public async Task Update_ReplacesTheTasksOnlyWhenTheyChange()
    {
        var world = new SprintWorld();
        var first = await world.ForecastAsync();
        var second = await world.ForecastAsync();
        var plan = await world.CreatedAsync(first, second);
        UpdateSprintPlanCommand Command(string name, params Guid[] ids) => new(world.ProjectId, plan.Id, name, 100, 0.5, 2_000, ids);

        var renamed = (await world.Update().HandleAsync(Command("Renamed", first, second), Ct)).Value;
        world.Plans.Replacements.ShouldBeEmpty();
        renamed.Name.ShouldBe("Renamed");
        renamed.Confidence.ShouldBe(0.5);

        var swapped = (await world.Update().HandleAsync(Command("Renamed", second, first), Ct)).Value;
        world.Plans.Replacements.ShouldHaveSingleItem().Select(item => item.PredictionId).ShouldBe([second, first]);
        swapped.ForecastIds.ShouldBe([second, first]);
        swapped.CreatedAt.ShouldBe(plan.CreatedAt);
    }

    [Fact]
    public async Task Update_MayKeepItsOwnName_ButNotTakeThatOfAnotherPlan()
    {
        var world = new SprintWorld();
        var id = await world.ForecastAsync();
        var first = await world.CreatedAsync(id);
        (await world.Create().HandleAsync(world.NewPlan(id) with { Name = "Other" }, Ct)).IsSuccess.ShouldBeTrue();
        UpdateSprintPlanCommand Command(string name) => new(world.ProjectId, first.Id, name, 100, null, null, [id]);

        (await world.Update().HandleAsync(Command("Sprint 12"), Ct)).IsSuccess.ShouldBeTrue();
        (await world.Update().HandleAsync(Command("Other"), Ct)).Error!.Code.ShouldBe("sprint_plan.name_taken");
    }

    [Fact]
    public async Task SomebodyElsesPlan_IsNotFound_ForEveryUseCase_ATeamLeadIncluded()
    {
        var world = new SprintWorld();
        var developer = world.Forecasts.AddMember(ProjectRole.Developer);
        var theirs = await world.ForecastAsync(developer);
        var plan = (await world.Create(developer).HandleAsync(world.NewPlan(theirs), Ct)).Value;
        var lead = world.Forecasts.TeamLead;

        var codes = new[]
        {
            (await world.Get(lead).HandleAsync(new GetSprintPlanQuery(world.ProjectId, plan.Id), Ct)).Error!.Code,
            (await world.Update(lead).HandleAsync(new UpdateSprintPlanCommand(world.ProjectId, plan.Id, "x", 1, null, null, [theirs]), Ct)).Error!.Code,
            (await world.Recompute(lead).HandleAsync(new RecomputeSprintPlanCommand(world.ProjectId, plan.Id), Ct)).Error!.Code,
            (await world.Delete(lead).HandleAsync(new DeleteSprintPlanCommand(world.ProjectId, plan.Id), Ct)).Error!.Code,
        };

        codes.ShouldAllBe(code => code == "sprint_plan.not_found");
        (await world.List(lead).HandleAsync(new ListSprintPlansQuery(world.ProjectId, 1, 20), Ct)).Value.TotalCount.ShouldBe(0);
        world.Plans.Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AStranger_GetsProjectNotFound_FromEveryUseCase()
    {
        var world = new SprintWorld();
        var stranger = Guid.NewGuid();
        var id = Guid.NewGuid();

        var codes = new[]
        {
            (await world.Create(stranger).HandleAsync(world.NewPlan(id), Ct)).Error!.Code,
            (await world.Preview(stranger).HandleAsync(new PreviewSprintPlanQuery(world.ProjectId, 1, null, null, [id]), Ct)).Error!.Code,
            (await world.Get(stranger).HandleAsync(new GetSprintPlanQuery(world.ProjectId, id), Ct)).Error!.Code,
            (await world.List(stranger).HandleAsync(new ListSprintPlansQuery(world.ProjectId, 1, 20), Ct)).Error!.Code,
            (await world.Update(stranger).HandleAsync(new UpdateSprintPlanCommand(world.ProjectId, id, "x", 1, null, null, [id]), Ct)).Error!.Code,
            (await world.Recompute(stranger).HandleAsync(new RecomputeSprintPlanCommand(world.ProjectId, id), Ct)).Error!.Code,
            (await world.Delete(stranger).HandleAsync(new DeleteSprintPlanCommand(world.ProjectId, id), Ct)).Error!.Code,
        };

        codes.ShouldAllBe(code => code == "project.not_found");
    }

    [Fact]
    public async Task Delete_RemovesThePlan_AndLeavesTheForecasts()
    {
        var world = new SprintWorld();
        var id = await world.ForecastAsync();
        var plan = await world.CreatedAsync(id);

        (await world.Delete().HandleAsync(new DeleteSprintPlanCommand(world.ProjectId, plan.Id), Ct)).IsSuccess.ShouldBeTrue();

        world.Plans.Items.ShouldBeEmpty();
        world.Forecasts.Predictions.Items.ShouldHaveSingleItem();
        (await world.Delete().HandleAsync(new DeleteSprintPlanCommand(world.ProjectId, plan.Id), Ct)).Error!.Code.ShouldBe("sprint_plan.not_found");
    }

    // ---- a change that is refused leaves the stored plan as it is --------------------------------------------------------

    /// <summary>Everything a stored plan holds.</summary>
    private static string Stored(SprintPlan plan) => Text(new
    {
        plan.Name,
        plan.CapacityMinutes,
        plan.Confidence,
        plan.Iterations,
        plan.Seed,
        plan.ForecastIds,
        plan.InputHash,
        plan.Result,
        plan.CreatedAt,
        plan.UpdatedAt,
        plan.ComputedAt,
    });

    [Theory]
    [InlineData(true, true)] // every task became a refusal
    [InlineData(false, false)] // every task lost its sample
    [InlineData(true, false)] // one of each
    public async Task RecomputeAndUpdate_WhenNoTaskCanTakePartAnyMore_AreRefused_AndThePlanStays(bool firstRefused, bool secondRefused)
    {
        var world = new SprintWorld();
        Guid[] ids = [await world.ForecastAsync(), await world.ForecastAsync()];
        var plan = await world.CreatedAsync(ids);
        var everything = world.Forecasts.History.Snapshot.Issues.Select(issue => issue.Id).ToArray();
        foreach (var (id, refused) in new[] { (ids[0], firstRefused), (ids[1], secondRefused) })
        {
            if (refused)
            {
                // A real recalculation that leaves no analog: the forecast becomes a refusal.
                await world.RecalculateAsync(id, 300, everything);
                world.Forecasts.Predictions.Items.Single(p => p.Id == id).Status.ShouldBe(ForecastStatus.Abstained);
            }
            else
            {
                world.Queries.WithoutSample.Add(id);
            }
        }

        var stored = world.Plans.Items.Single();
        var before = Stored(stored);
        var records = world.Audit.Records.Count;
        world.Forecasts.World.Time.Advance(TimeSpan.FromMinutes(1));

        var recomputed = await world.Recompute().HandleAsync(new RecomputeSprintPlanCommand(world.ProjectId, plan.Id), Ct);
        var updated = await world.Update().HandleAsync(
            new UpdateSprintPlanCommand(world.ProjectId, plan.Id, "Renamed", 100, 0.5, 3_000, [ids[1], ids[0]]), Ct);

        foreach (var (result, order) in new[] { (recomputed, ids), (updated, new[] { ids[1], ids[0] }) })
        {
            result.Error!.Code.ShouldBe("sprint_plan.no_forecastable_items");
            result.Error.Type.ShouldBe(ErrorType.Conflict);
            var excluded = (IReadOnlyList<SprintExcludedDto>)result.Error.Extensions!["excluded"]!;
            excluded.Select(item => item.ForecastId).ShouldBe(order);
            excluded.Select(item => item.Reason).ShouldBe(order.Select(id =>
                (id == ids[0] ? firstRefused : secondRefused) ? SprintExclusionReason.Refused : SprintExclusionReason.SampleUnavailable));
        }

        Stored(stored).ShouldBe(before);
        world.Plans.Replacements.ShouldBeEmpty();
        world.Audit.Records.Count.ShouldBe(records);
        (await world.Get().HandleAsync(new GetSprintPlanQuery(world.ProjectId, plan.Id), Ct)).Value.IsStale.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null, 1, "sprint_plan.invalid_capacity", "capacityMinutes", "required")]
    [InlineData(0, 1, "sprint_plan.invalid_capacity", "capacityMinutes", "out_of_range")]
    [InlineData(-5, 1, "sprint_plan.invalid_capacity", "capacityMinutes", "out_of_range")]
    [InlineData(100, 51, "sprint_plan.too_many_items", "forecastIds", "too_many")]
    public async Task Update_WithAnInvalidCapacityOrTooManyTasks_HasItsOwnCode_AndThePlanStays(
        int? capacity, int tasks, string code, string field, string fieldCode)
    {
        var world = new SprintWorld();
        var id = await world.ForecastAsync();
        var plan = await world.CreatedAsync(id);
        var stored = world.Plans.Items.Single();
        var before = Stored(stored);
        var records = world.Audit.Records.Count;
        Guid[] ids = tasks == 1 ? [id] : [.. Enumerable.Range(0, tasks).Select(_ => Guid.NewGuid())];
        world.Forecasts.World.Time.Advance(TimeSpan.FromMinutes(1));

        var result = await world.Update().HandleAsync(
            new UpdateSprintPlanCommand(world.ProjectId, plan.Id, "Renamed", capacity, null, null, ids), Ct);

        result.Error!.Code.ShouldBe(code);
        result.Error.Type.ShouldBe(ErrorType.Validation);
        result.Error.FieldErrors![field].ShouldBe([fieldCode]);
        Stored(stored).ShouldBe(before);
        world.Plans.Replacements.ShouldBeEmpty();
        world.Audit.Records.Count.ShouldBe(records);
    }

    // ---- preview and list ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_AnswersAsTheSavedPlan_AndSavesAndRecordsNothing()
    {
        var world = new SprintWorld();
        var first = await world.ForecastAsync();
        var second = await world.ForecastAsync();
        var records = world.Audit.Records.Count;

        var preview = (await world.Preview().HandleAsync(new PreviewSprintPlanQuery(world.ProjectId, 2_000, null, 2_000, [first, second]), Ct)).Value;

        world.Plans.Items.ShouldBeEmpty();
        world.Audit.Records.Count.ShouldBe(records);
        preview.Confidence.ShouldBe(0.85);
        preview.Iterations.ShouldBe(2_000);

        var saved = await world.CreatedAsync(first, second);
        Text(preview.Result).ShouldBe(Text(saved.Result));
    }

    [Fact]
    public async Task List_ShowsYourPlans_TheMostRecentlyChangedFirst_InPages()
    {
        var world = new SprintWorld();
        var id = await world.ForecastAsync();
        var first = await world.CreatedAsync(id);
        world.Forecasts.World.Time.Advance(TimeSpan.FromMinutes(1));
        var second = (await world.Create().HandleAsync(world.NewPlan(id) with { Name = "Next" }, Ct)).Value;

        var page = (await world.List().HandleAsync(new ListSprintPlansQuery(world.ProjectId, 1, 1), Ct)).Value;

        page.TotalCount.ShouldBe(2);
        var item = page.Items.ShouldHaveSingleItem();
        item.Id.ShouldBe(second.Id);
        item.ItemCount.ShouldBe(1);
        item.P50Minutes.ShouldBe(second.Result.P50Minutes);
        item.PFit.ShouldBe(second.Result.PFit);
        item.RecommendedCount.ShouldBe(second.Result.RecommendedCount);
        (await world.List().HandleAsync(new ListSprintPlansQuery(world.ProjectId, 2, 1), Ct)).Value.Items.Single().Id.ShouldBe(first.Id);
        (await world.List().HandleAsync(new ListSprintPlansQuery(world.ProjectId, 3, 1), Ct)).Value.Items.ShouldBeEmpty();
    }

    // ---- validators ------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, Func<CreateSprintPlanCommand, CreateSprintPlanCommand>> InvalidFields() => new()
    {
        { "name", "required", c => c with { Name = null } },
        { "name", "required", c => c with { Name = "   " } },
        { "name", "too_long", c => c with { Name = new string('n', 201) } },
        { "confidence", "invalid", c => c with { Confidence = 0.8 } },
        { "iterations", "out_of_range", c => c with { Iterations = 1_999 } },
        { "iterations", "out_of_range", c => c with { Iterations = 50_001 } },
        { "forecastIds", "required", c => c with { ForecastIds = null } },
        { "forecastIds", "required", c => c with { ForecastIds = [] } },
        { "forecastIds", "duplicate", c => c with { ForecastIds = [c.ForecastIds![0], c.ForecastIds[0]] } },
    };

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task Validator_InvalidField_ReportsItsCode(string field, string code, Func<CreateSprintPlanCommand, CreateSprintPlanCommand> break_)
    {
        var command = break_(new CreateSprintPlanCommand(Guid.NewGuid(), "Sprint", 100, null, null, [Guid.NewGuid()]));

        var created = await new CreateSprintPlanValidator().ValidateAsync(command, Ct);
        var updated = await new UpdateSprintPlanValidator().ValidateAsync(
            new UpdateSprintPlanCommand(command.ProjectId, Guid.NewGuid(), command.Name, command.CapacityMinutes, command.Confidence, command.Iterations, command.ForecastIds), Ct);

        foreach (var result in new[] { created, updated })
        {
            result.Errors.ShouldContain(e => JsonNamingPolicy.CamelCase.ConvertName(e.PropertyName) == field && e.ErrorCode == code);
        }

        if (field != "name")
        {
            var previewed = await new PreviewSprintPlanValidator().ValidateAsync(
                new PreviewSprintPlanQuery(command.ProjectId, command.CapacityMinutes, command.Confidence, command.Iterations, command.ForecastIds), Ct);
            previewed.Errors.ShouldContain(e => JsonNamingPolicy.CamelCase.ConvertName(e.PropertyName) == field && e.ErrorCode == code);
        }
    }

    [Theory]
    [InlineData(0.5, 2_000)]
    [InlineData(0.7, 50_000)]
    [InlineData(0.85, null)]
    [InlineData(0.95, 10_000)]
    public async Task Validator_TheAllowedValues_AreValid(double confidence, int? iterations)
    {
        var command = new CreateSprintPlanCommand(Guid.NewGuid(), new string('n', 200), 1, confidence, iterations, [Guid.NewGuid()]);

        (await new CreateSprintPlanValidator().ValidateAsync(command, Ct)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task ListValidator_PagingOutOfRange_IsRefused(int page, int pageSize)
        => (await new ListSprintPlansValidator().ValidateAsync(new ListSprintPlansQuery(Guid.NewGuid(), page, pageSize), Ct)).IsValid.ShouldBeFalse();
}
