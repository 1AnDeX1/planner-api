using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Forecasts;
using Planner.Application.Features.Issues;
using Planner.Application.Features.Overview;
using Planner.Application.Features.Projects;
using Planner.Application.Features.Sync;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Projects;
using Planner.Domain.Sprints;
using Planner.Domain.Sync;

namespace Planner.Application.UnitTests.Features;

/// <summary>Plan 18, block 4: what the first page of a project says, to whom, and that it asks about nobody else.</summary>
public class ProjectOverviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Types : IFacetsQueries
    {
        public List<FacetValueDto> Values { get; } = [];

        public Task<FacetsDto> GetAsync(Guid projectId, int maxLabels, CancellationToken ct) => throw new NotSupportedException("the overview reads the types only");

        public Task<IReadOnlyList<FacetValueDto>> GetTypesAsync(Guid projectId, CancellationToken ct) => Task.FromResult<IReadOnlyList<FacetValueDto>>(Values);
    }

    private sealed class Forecasts : IPredictionQueries
    {
        public List<ForecastListItemDto> Items { get; } = [];

        public List<LinkedForecastRow> Linked { get; } = [];

        public List<Guid> UsersAsked { get; } = [];

        public (int Page, int PageSize)? Asked { get; private set; }

        public Task<PagedResult<ForecastListItemDto>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
        {
            UsersAsked.Add(userId);
            Asked = (page, pageSize);
            return Task.FromResult(new PagedResult<ForecastListItemDto>([.. Items.Take(pageSize)], page, pageSize, Items.Count));
        }

        public Task<IReadOnlyList<LinkedForecastRow>> ListOwnLinkedAsync(Guid projectId, Guid userId, CancellationToken ct)
        {
            UsersAsked.Add(userId);
            return Task.FromResult<IReadOnlyList<LinkedForecastRow>>(Linked);
        }

        public Task<IReadOnlyList<ForecastExportRow>> ListForExportAsync(Guid projectId, Guid userId, ForecastExportCriteria criteria, CancellationToken ct)
            => throw new NotSupportedException();
    }

    private sealed class Plans : ISprintPlanQueries
    {
        public List<SprintPlanSummary> Items { get; } = [];

        public List<Guid> UsersAsked { get; } = [];

        public Task<IReadOnlyList<SprintCandidate>> ListCandidatesAsync(Guid projectId, Guid userId, IReadOnlyCollection<Guid> forecastIds, CancellationToken ct)
            => throw new NotSupportedException();

        public Task<PagedResult<SprintPlanSummary>> ListAsync(Guid projectId, Guid userId, int page, int pageSize, CancellationToken ct)
        {
            UsersAsked.Add(userId);
            return Task.FromResult(new PagedResult<SprintPlanSummary>([.. Items.Take(pageSize)], page, pageSize, Items.Count));
        }
    }

    private sealed class Scene
    {
        public Scene()
        {
            World = new TrackerWorld();
            World.SyncSettings.IncrementalEnabled = true;
            Project = World.AddProject(World.AddConnection());
            Developer = World.AddUserAsMember(Project, "dev@example.com", ProjectRole.Developer, "Dana").Id;
        }

        public TrackerWorld World { get; }

        public Project Project { get; }

        public Guid Developer { get; }

        public Guid TeamLead => World.UserId;

        public Types Facets { get; } = new();

        public Forecasts Predictions { get; } = new();

        public Plans SprintPlans { get; } = new();

        public Task<Result<ProjectOverviewDto>> Overview(Guid userId)
            => new GetProjectOverviewHandler(
                    new FakeProjectAccess(new FakeCurrentUser(userId), World.Projects),
                    World.ProjectQueries,
                    World.Readiness,
                    World.Dtos,
                    Facets,
                    World.Schedules,
                    Predictions,
                    SprintPlans,
                    Microsoft.Extensions.Options.Options.Create(World.SyncSettings),
                    World.Time)
                .HandleAsync(new GetProjectOverviewQuery(Project.Id), Ct);
    }

    private static ForecastListItemDto Item(string title)
        => new(Guid.NewGuid(), title, DateTimeOffset.UnixEpoch, 1, ForecastStatus.Ok, 1, 2, 3, null, null, null, null, null, ActualStatus.NotLinked, null, null);

    [Fact]
    public async Task ANewProject_AnswersWithZerosAndNulls()
    {
        var scene = new Scene();

        var page = (await scene.Overview(scene.TeamLead)).Value;

        page.ProjectId.ShouldBe(scene.Project.Id);
        page.Data.Sufficient.ShouldBeFalse();
        page.Data.Readiness.EligibleCount.ShouldBe(0);
        page.Data.Readiness.Level.ShouldBe(ReadinessLevel.Red);
        page.Sync.ShouldBe(new SyncScheduleDto(AutoSyncMode.Off, null, null, 0));
        page.Forecasts.Total.ShouldBe(0);
        page.Forecasts.WithFact.ShouldBe(0);
        page.Forecasts.WithinRange.ShouldBe(0);
        page.Forecasts.WaitingForFact.ShouldBe(0);
        page.Forecasts.Recent.ShouldBeEmpty();
        page.SprintPlans.ShouldBe(new OverviewSprintPlansDto(0, null));
        page.Coverage!.TypeCount.ShouldBe(0);
        page.Coverage.ForecastableTypeCount.ShouldBe(0);
        page.Coverage.Types.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public async Task TheData_IsSufficientWhenATypeHasNMinUsableIssues(int storyCount, bool sufficient)
    {
        var scene = new Scene(); // nMin 5 by default
        scene.World.Readiness.Eligible = 12;
        scene.Facets.Values.AddRange([new("story", storyCount), new("bug", 4), new("task", 3)]);

        var page = (await scene.Overview(scene.TeamLead)).Value;

        page.Data.Sufficient.ShouldBe(sufficient);
        page.Data.Readiness.NMin.ShouldBe(5);
        page.Coverage!.TypeCount.ShouldBe(3);
        page.Coverage.ForecastableTypeCount.ShouldBe(sufficient ? 1 : 0);
        page.Coverage.Types.Select(type => (type.Type, type.EligibleCount, type.Forecastable))
            .ShouldBe([("story", storyCount, sufficient), ("bug", 4, false), ("task", 3, false)]);
    }

    [Fact]
    public async Task TheForecasts_AreCounted_AndOnlyTheLatestFiveAreListed()
    {
        var scene = new Scene();
        scene.Predictions.Items.AddRange(Enumerable.Range(1, 9).Select(i => Item($"forecast {i}")));
        scene.Predictions.Linked.AddRange(
        [
            new(ForecastStatus.Ok, 100, 400, 100, ActualStatus.Available),
            new(ForecastStatus.Ok, 100, 400, 400, ActualStatus.Available),
            new(ForecastStatus.Ok, 100, 400, 401, ActualStatus.Available),
            new(ForecastStatus.Ok, 100, 400, null, ActualStatus.Pending),
            new(ForecastStatus.Ok, 100, 400, null, ActualStatus.Unavailable),
            new(ForecastStatus.Abstained, null, null, 50, ActualStatus.Available),
            new(ForecastStatus.Abstained, null, null, null, ActualStatus.Pending),
        ]);

        var forecasts = (await scene.Overview(scene.Developer)).Value.Forecasts;

        forecasts.Total.ShouldBe(9);
        forecasts.WithFact.ShouldBe(3, "a refusal has no range to be judged by");
        forecasts.WithinRange.ShouldBe(2);
        forecasts.WaitingForFact.ShouldBe(2, "the one that never gets a fact is not waiting");
        forecasts.Recent.Select(item => item.Title).ShouldBe(["forecast 1", "forecast 2", "forecast 3", "forecast 4", "forecast 5"]);
        scene.Predictions.Asked.ShouldBe((1, 5));
    }

    [Fact]
    public async Task TheSprintPlans_AreCounted_WithTheLatestOne()
    {
        var scene = new Scene();
        var changed = new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.Zero);
        var latest = new SprintPlanSummary(Guid.NewGuid(), "Sprint 13", 600, 0.85, [Guid.NewGuid(), Guid.NewGuid()], "hash", null!, changed, changed);
        scene.SprintPlans.Items.Add(latest);
        scene.SprintPlans.Items.Add(latest with { Id = Guid.NewGuid(), Name = "Sprint 12" });

        var plans = (await scene.Overview(scene.Developer)).Value.SprintPlans;

        plans.ShouldBe(new OverviewSprintPlansDto(2, new OverviewSprintPlanDto(latest.Id, "Sprint 13", 2, changed)));
    }

    [Fact]
    public async Task TheSync_IsTheOneOfTheSchedule()
    {
        var scene = new Scene();
        var now = scene.World.Time.GetUtcNow();
        scene.Project.ChangeAutoSyncMode(AutoSyncMode.Daily, now);
        var run = SyncRun.Queue(scene.Project.Id, SyncKind.Incremental, null, now.AddHours(-1));
        run.Fail(now.AddHours(-1), "tracker.credentials_rejected", null);
        scene.World.SyncRuns.Add(run);

        var sync = (await scene.Overview(scene.Developer)).Value.Sync;

        sync.ShouldBe((await scene.World.GetSyncSchedule().HandleAsync(new GetSyncScheduleQuery(scene.Project.Id), Ct)).Value);
        sync.SuspensionReason.ShouldBe(SyncSuspensionReason.CredentialsRejected);
        sync.ConsecutiveFailures.ShouldBe(1);
    }

    [Fact]
    public async Task EverybodyIsAskedAboutAsThemselves_AndOnlyTheLeadGetsTheCoverage()
    {
        var scene = new Scene();

        foreach (var (user, coverage) in new[] { (scene.Developer, false), (scene.TeamLead, true) })
        {
            scene.Predictions.UsersAsked.Clear();
            scene.SprintPlans.UsersAsked.Clear();

            var page = (await scene.Overview(user)).Value;

            (page.Coverage is not null).ShouldBe(coverage);
            scene.Predictions.UsersAsked.Distinct().ShouldBe([user]);
            scene.SprintPlans.UsersAsked.ShouldBe([user]);
        }
    }

    [Fact]
    public async Task AStranger_SeesNoProject_AndNothingIsAsked()
    {
        var scene = new Scene();

        var result = await scene.Overview(Guid.NewGuid());

        result.Error!.Code.ShouldBe("project.not_found");
        scene.Predictions.UsersAsked.ShouldBeEmpty();
        scene.SprintPlans.UsersAsked.ShouldBeEmpty();
    }
}
