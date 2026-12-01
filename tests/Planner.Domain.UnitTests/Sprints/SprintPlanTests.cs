using Planner.Domain.Common;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Sprints;

namespace Planner.Domain.UnitTests.Sprints;

/// <summary>Plan 16: which forecasts take part in a plan, what makes it stale and what the aggregate refuses.</summary>
[Trait("Plan", "16")]
[Trait("UC", "UC-11")]
public class SprintPlanTests
{
    private static readonly Guid ProjectId = Guid.CreateVersion7();
    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.FromHours(2));
    private static readonly SprintPlanSettings Settings = new(600, 0.85, 2_000);

    private static SprintCandidate Ok(int[]? sample = null, int? estimate = null, Guid? id = null)
        => new(id ?? Guid.CreateVersion7(), ProjectId, Owner, ForecastStatus.Ok, null, sample ?? [60, 120, 180], estimate, Confidence.Medium);

    private static SprintCandidate Refused(AbstainReason reason = AbstainReason.TooFewIssues, int? estimate = null)
        => new(Guid.CreateVersion7(), ProjectId, Owner, ForecastStatus.Abstained, reason, null, estimate, null);

    private static SprintCandidate Old(int? estimate = null)
        => new(Guid.CreateVersion7(), ProjectId, Owner, ForecastStatus.Ok, null, null, estimate, Confidence.High);

    private static SprintPlan Create(params SprintCandidate[] candidates)
        => SprintPlan.Create(ProjectId, Owner, "Sprint 12", Settings, candidates, Now);

    // ---- who takes part -------------------------------------------------------------------------------------------

    [Fact]
    public void RefusalsAndForecastsWithoutASample_AreExcludedWithTheirReason_AndKeepTheirPlace()
    {
        var refused = Refused(AbstainReason.SpreadTooLarge, estimate: 1000);
        var first = Ok(estimate: 100);
        var old = Old(estimate: 2000);
        var second = Ok(estimate: null);

        var plan = Create(refused, first, old, second);

        plan.Result.Excluded.ShouldBe(
        [
            new SprintExcludedItem(refused.ForecastId, 1, SprintExclusionReason.Refused, AbstainReason.SpreadTooLarge),
            new SprintExcludedItem(old.ForecastId, 3, SprintExclusionReason.SampleUnavailable, null),
        ]);
        plan.Result.Items.Select(item => (item.ForecastId, item.Position)).ShouldBe([(first.ForecastId, 2), (second.ForecastId, 4)]);
        plan.Result.Prefixes.Select(prefix => (prefix.ForecastId, prefix.Count)).ShouldBe([(first.ForecastId, 1), (second.ForecastId, 2)]);
        plan.ForecastIds.ShouldBe([refused.ForecastId, first.ForecastId, old.ForecastId, second.ForecastId]);

        // Only the estimates of the tasks of the sum are added up.
        plan.Result.HumanEstimateSumMinutes.ShouldBe(100);
        plan.Result.ItemsWithHumanEstimate.ShouldBe(1);
    }

    [Fact]
    public void WithoutAnyEstimate_TheSumOfTheEstimatesIsNull()
    {
        var plan = Create(Ok(), Ok());

        plan.Result.HumanEstimateSumMinutes.ShouldBeNull();
        plan.Result.ItemsWithHumanEstimate.ShouldBe(0);
    }

    [Fact]
    public void EveryEstimateOfTheTasksOfTheSum_IsAddedUp()
    {
        var plan = Create(Ok(estimate: 90), Ok(estimate: 210));

        plan.Result.HumanEstimateSumMinutes.ShouldBe(300);
        plan.Result.ItemsWithHumanEstimate.ShouldBe(2);
        plan.Result.Items.Select(item => item.UserEstimateMinutes).ShouldBe([90, 210]);
        plan.Result.Items.ShouldAllBe(item => item.Confidence == Confidence.Medium && item.SampleSize == 3);
    }

    [Fact]
    public void APlanOfWhichNothingCanBeForecast_IsRefused()
    {
        SprintComputation.HasForecastable([Refused(), Old()]).ShouldBeFalse();

        Should.Throw<DomainException>(() => Create(Refused(), Old()));
    }

    // ---- the aggregate --------------------------------------------------------------------------------------------

    [Fact]
    public void Create_KeepsTheSettingsTheSeedAndTheComputedResult()
    {
        SprintCandidate[] candidates = [Ok(), Ok([30, 600])];

        var plan = Create(candidates);

        plan.ProjectId.ShouldBe(ProjectId);
        plan.OwnerUserId.ShouldBe(Owner);
        plan.Name.ShouldBe("Sprint 12");
        plan.Settings.ShouldBe(Settings);
        plan.Seed.ShouldBe(SprintPlanRules.DefaultSeed);
        plan.CreatedAt.ShouldBe(Now.ToUniversalTime());
        plan.UpdatedAt.ShouldBe(plan.CreatedAt);
        plan.ComputedAt.ShouldBe(plan.CreatedAt);
        plan.InputHash.ShouldBe(SprintComputation.InputHash(candidates));
        plan.Result.P50Minutes.ShouldBe(SprintComputation.Compute(candidates, Settings, plan.Seed).P50Minutes);
        plan.Items.Select(item => (item.PlanId, item.Position)).ShouldBe([(plan.Id, 1), (plan.Id, 2)]);
        plan.IsStale(candidates).ShouldBeFalse();
    }

    [Fact]
    public void Update_ReplacesEverything_AndKeepsTheCreationAndTheSeed()
    {
        var first = Ok();
        var second = Ok([300]);
        var plan = Create(first);

        plan.Update("Renamed", new SprintPlanSettings(100, 0.5, 3_000), [second, first], Now.AddHours(1));

        plan.Name.ShouldBe("Renamed");
        plan.CapacityMinutes.ShouldBe(100);
        plan.Confidence.ShouldBe(0.5);
        plan.Iterations.ShouldBe(3_000);
        plan.ForecastIds.ShouldBe([second.ForecastId, first.ForecastId]);
        plan.CreatedAt.ShouldBe(Now.ToUniversalTime());
        plan.UpdatedAt.ShouldBe(Now.AddHours(1).ToUniversalTime());
        plan.Seed.ShouldBe(SprintPlanRules.DefaultSeed);
        plan.Result.FitProbability.ShouldBe(0);
    }

    [Fact]
    public void Recompute_TakesTheSameTasksInTheirOrder_AndNoOthers()
    {
        var first = Ok([60]);
        var second = Ok([90]);
        var plan = Create(first, second);
        var changed = first with { SampleMinutes = [600] };

        plan.IsStale([changed, second]).ShouldBeTrue();
        var items = plan.Items.ToList();
        plan.Recompute([changed, second], Now.AddDays(1));

        plan.Items.ShouldBe(items, "the rows of the tasks stay as they are");

        plan.IsStale([changed, second]).ShouldBeFalse();
        plan.Result.P50Minutes.ShouldBe(690);
        plan.ComputedAt.ShouldBe(Now.AddDays(1).ToUniversalTime());
        Should.Throw<DomainException>(() => plan.Recompute([second, changed], Now));
        Should.Throw<DomainException>(() => plan.Recompute([changed], Now));
        Should.Throw<DomainException>(() => plan.Recompute([changed, Ok()], Now));
    }

    [Fact]
    public void Create_RefusesAForecastOfAnotherProjectOrUser()
    {
        var own = Ok();

        Should.Throw<DomainException>(() => Create(own, Ok() with { ProjectId = Guid.CreateVersion7() }));
        Should.Throw<DomainException>(() => Create(own, Ok() with { OwnerUserId = Guid.CreateVersion7() }));
        Should.Throw<DomainException>(() => Create(own, Ok() with { OwnerUserId = null }));
        Should.Throw<DomainException>(() => Create(own, own));
    }

    [Fact]
    public void Create_RefusesSettingsOutOfTheirBounds()
    {
        var candidates = new[] { Ok() };
        SprintPlan With(SprintPlanSettings settings, string name = "x") => SprintPlan.Create(ProjectId, Owner, name, settings, candidates, Now);

        Should.Throw<DomainException>(() => With(Settings with { CapacityMinutes = 0 }));
        Should.Throw<DomainException>(() => With(Settings with { Confidence = 0.8 }));
        Should.Throw<DomainException>(() => With(Settings with { Iterations = 1_999 }));
        Should.Throw<DomainException>(() => With(Settings with { Iterations = 50_001 }));
        Should.Throw<DomainException>(() => With(Settings, " "));
        Should.Throw<DomainException>(() => With(Settings, new string('n', SprintPlanRules.MaxNameLength + 1)));
        Should.Throw<DomainException>(() => Create());
        Should.Throw<DomainException>(() => Create([.. Enumerable.Range(0, SprintPlanRules.MaxItems + 1).Select(_ => Ok())]));
        Create([.. Enumerable.Range(0, SprintPlanRules.MaxItems).Select(_ => Ok())]).Items.Count.ShouldBe(50);
    }

    // ---- what makes a plan stale --------------------------------------------------------------------------------------

    [Fact]
    public void TheInputHash_FollowsTheSamplesTheEstimatesAndTheExclusions_NotTheOrder()
    {
        var first = Ok([60, 120], estimate: 100);
        var second = Old(estimate: 50);
        var hash = SprintComputation.InputHash([first, second]);

        hash.Length.ShouldBe(64);
        SprintComputation.InputHash([second, first]).ShouldBe(hash);
        SprintComputation.InputHash([first with { Confidence = Confidence.Low }, second]).ShouldBe(hash);

        // The sample, the estimate of either task (an excluded one too) and why a task is excluded.
        SprintComputation.InputHash([first with { SampleMinutes = [60, 121] }, second]).ShouldNotBe(hash);
        SprintComputation.InputHash([first with { UserEstimateMinutes = 101 }, second]).ShouldNotBe(hash);
        SprintComputation.InputHash([first with { UserEstimateMinutes = null }, second]).ShouldNotBe(hash);
        SprintComputation.InputHash([first, second with { UserEstimateMinutes = 51 }]).ShouldNotBe(hash);
        SprintComputation.InputHash([first, second with { SampleMinutes = [10] }]).ShouldNotBe(hash);
        SprintComputation.InputHash([first, second with { Status = ForecastStatus.Abstained, AbstainReason = AbstainReason.NoSimilar }]).ShouldNotBe(hash);
        SprintComputation.InputHash([first]).ShouldNotBe(hash);
    }

    [Fact]
    public void AChangeOfTheEstimateAlone_MakesThePlanStale()
    {
        var task = Ok(estimate: 100);
        var plan = Create(task);

        plan.IsStale([task]).ShouldBeFalse();
        plan.IsStale([task with { UserEstimateMinutes = 200 }]).ShouldBeTrue();
    }
}
