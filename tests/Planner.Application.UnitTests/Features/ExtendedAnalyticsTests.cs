using System.Text.Json;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Analytics;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Forecasting.Engines;
using Planner.Domain.Forecasting.Model;
using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>
/// Plan 18, block 2: the new analytics on small sets with a known answer, the rule of small groups (with nothing to subtract), the empty
/// states and who may see what.
/// </summary>
public class ExtendedAnalyticsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Ann = Guid.NewGuid();
    private static readonly Guid Ben = Guid.NewGuid();
    private static readonly Guid Cat = Guid.NewGuid();
    private static readonly Guid Dan = Guid.NewGuid();

    private sealed class Scene
    {
        public Scene(int kMinGroup = 3)
        {
            World = new TrackerWorld();
            Project = World.AddProject(World.AddConnection());
            Developer = World.AddUserAsMember(Project, "dev@example.com", ProjectRole.Developer, "Dana").Id;
            Project.ChangeForecastParameters(Project.ForecastParameters with { KMinGroup = kMinGroup }, World.Time.GetUtcNow());
        }

        public TrackerWorld World { get; }

        public Project Project { get; }

        public FakeAccuracyQueries Queries { get; } = new();

        public FakeHistoryProvider History { get; } = new();

        public Guid Developer { get; }

        public Guid TeamLead => World.UserId;

        private FakeProjectAccess AccessOf(Guid userId) => new(new FakeCurrentUser(userId), World.Projects);

        public Task<Result<CalibrationDto>> Calibration(Guid userId)
            => new GetCalibrationAnalyticsHandler(AccessOf(userId), World.ProjectQueries, Queries)
                .HandleAsync(new GetCalibrationAnalyticsQuery(Project.Id), Ct);

        public Task<Result<TypeAnalyticsDto>> ByType(Guid userId)
            => new GetTypeAnalyticsHandler(AccessOf(userId), World.ProjectQueries, Queries)
                .HandleAsync(new GetTypeAnalyticsQuery(Project.Id), Ct);

        public Task<Result<DataCoverageDto>> Coverage(Guid userId)
            => new GetDataCoverageAnalyticsHandler(AccessOf(userId), World.ProjectQueries, Queries)
                .HandleAsync(new GetDataCoverageAnalyticsQuery(Project.Id), Ct);

        public Task<Result<SystemVsHumanDto>> SystemVsHuman(Guid userId)
            => new GetSystemVsHumanAnalyticsHandler(
                    AccessOf(userId), World.ProjectQueries, Queries, History, new FakeModelProvider(), new ClusterForecastEngine(), World.Time)
                .HandleAsync(new GetSystemVsHumanAnalyticsQuery(Project.Id), Ct);
    }

    /// <summary>A forecast of 100 / 200 / 400 minutes with the given actual time.</summary>
    private static ResolvedForecast Resolved(Guid? author, int actual, string? type = "story", int month = 8)
        => new(new DateTimeOffset(2026, month, 15, 12, 0, 0, TimeSpan.Zero), author, type, 100, 200, 400, actual);

    // ---- calibration

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Calibration_WithoutForecasts_IsNoData_NotAnError()
    {
        var scene = new Scene();

        var result = await scene.Calibration(scene.Developer);

        var page = result.Value;
        page.Status.ShouldBe(AnalyticsStatus.NoData);
        page.HiddenReason.ShouldBeNull();
        page.ForecastCount.ShouldBe(0);
        page.WithinRangeShare.ShouldBeNull();
        page.MedianActualToP50.ShouldBeNull();
        page.Buckets.ShouldBeEmpty();
        page.MinAuthors.ShouldBe(3);
        page.NominalCoverage.ShouldBe(0.7);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Calibration_OfTooFewAuthors_IsHidden_WithEveryNumberNull()
    {
        var scene = new Scene();
        scene.Queries.Resolved = [Resolved(Ann, 100), Resolved(Ben, 200), Resolved(Ann, 300), Resolved(null, 50)];

        var page = (await scene.Calibration(scene.TeamLead)).Value;

        page.Status.ShouldBe(AnalyticsStatus.Hidden);
        page.HiddenReason.ShouldBe(AnalyticsHiddenReason.SmallGroup);
        page.ForecastCount.ShouldBeNull();
        page.WithinRangeShare.ShouldBeNull();
        page.MedianActualToP50.ShouldBeNull();
        page.Buckets.ShouldBeEmpty();
        page.ExcludesHiddenGroups.ShouldBeTrue();
        page.HiddenMonthCount.ShouldBe(1);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Calibration_CountsTheHitsTheMedianAndTheBuckets_OfTheShownMonthsOnly()
    {
        var scene = new Scene();

        // August, three authors: ratios 0.2, 0.5, 1.0, 2.0, 2.05 and 5.0. September, one author: left out.
        scene.Queries.Resolved =
        [
            Resolved(Ann, 40), Resolved(Ben, 100), Resolved(Cat, 200), Resolved(Ann, 400), Resolved(Ben, 410), Resolved(Cat, 1000),
            Resolved(Ann, 10, month: 9), Resolved(Ann, 10, month: 9),
        ];

        var page = (await scene.Calibration(scene.Developer)).Value;

        page.Status.ShouldBe(AnalyticsStatus.Ok);
        page.ForecastCount.ShouldBe(6);
        page.LowData.ShouldBeFalse();
        page.WithinRangeShare!.Value.ShouldBe(3.0 / 6, 1e-12, "100, 200 and 400 are inside [100, 400], the edges included");
        page.MedianActualToP50!.Value.ShouldBe((1.0 + 2.0) / 2, 1e-12);
        page.ExcludesHiddenGroups.ShouldBeTrue();
        page.HiddenMonthCount.ShouldBe(1);

        page.Buckets.Count.ShouldBe(10);
        page.Buckets[0].From.ShouldBeNull();
        page.Buckets[0].To.ShouldBe(0.25);
        page.Buckets[^1].From.ShouldBe(4);
        page.Buckets[^1].To.ShouldBeNull();
        page.Buckets.Skip(1).Select(bucket => bucket.From).ShouldBe(page.Buckets.SkipLast(1).Select(bucket => bucket.To), "the buckets touch");

        // A ratio on an edge belongs to the bucket that starts there: 0.5 to [0.5, 0.71), 1 to [1, 1.41), 2 to [2, 2.83).
        page.Buckets.Select(bucket => bucket.Count).ShouldBe([1, 0, 0, 1, 0, 1, 0, 2, 0, 1]);
        page.Buckets[3].From.ShouldBe(0.5);
        page.Buckets[5].From.ShouldBe(1);
        page.Buckets[7].From.ShouldBe(2);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Calibration_FewForecasts_AreShownButMarkedAsLowData()
    {
        var scene = new Scene();
        scene.Queries.Resolved = [Resolved(Ann, 200), Resolved(Ben, 200), Resolved(Cat, 200)];

        var page = (await scene.Calibration(scene.Developer)).Value;

        page.Status.ShouldBe(AnalyticsStatus.Ok);
        page.LowData.ShouldBeTrue();
        page.ForecastCount.ShouldBe(3);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Calibration_TheBarIsTheProjectsGroupSize()
    {
        var scene = new Scene(kMinGroup: 4);
        scene.Queries.Resolved = [Resolved(Ann, 200), Resolved(Ben, 200), Resolved(Cat, 200)];

        var page = (await scene.Calibration(scene.Developer)).Value;

        page.MinAuthors.ShouldBe(4);
        page.Status.ShouldBe(AnalyticsStatus.Hidden);
    }

    // ---- by type

    private static IEnumerable<ResolvedForecast> Of(string? type, int count, params Guid[] authors)
        => Enumerable.Range(0, count).Select(i => Resolved(authors[i % authors.Length], 200, type));

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task ByType_ShowsTheBigGroups_AndHidesTheSmallOnes_WhoseSumIsItselfAGroup()
    {
        var scene = new Scene();
        scene.Queries.Resolved =
        [
            .. Of("story", 6, Ann, Ben, Cat),
            .. Of("bug", 3, Ann, Ben, Cat),
            .. Of("spike", 2, Ann, Ben),
            .. Of("task", 1, Cat),
        ];

        var page = (await scene.ByType(scene.Developer)).Value;

        page.Status.ShouldBe(AnalyticsStatus.Ok);
        page.Types.Select(type => type.Type).ShouldBe(["story", "bug", "spike", "task"]);
        var story = page.Types[0];
        story.ShouldBe(new TypeAccuracyDto("story", false, null, false, 6, 1.0, 1.0));
        page.Types[1].LowData.ShouldBeTrue();
        foreach (var hidden in page.Types.Skip(2))
        {
            hidden.ShouldBe(new TypeAccuracyDto(hidden.Type, true, AnalyticsHiddenReason.SmallGroup, false, null, null, null));
        }
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task ByType_ALoneSmallGroup_TakesTheSmallestShownOneWithIt_SoThatNothingCanBeSubtracted()
    {
        var scene = new Scene();
        scene.Queries.Resolved =
        [
            .. Of("story", 6, Ann, Ben, Cat),
            .. Of("bug", 4, Ann, Ben, Cat),
            .. Of("spike", 1, Dan),
        ];

        var calibration = (await scene.Calibration(scene.Developer)).Value;
        var page = (await scene.ByType(scene.Developer)).Value;

        // Total (11) minus the shown types must not be the one forecast of one author.
        page.Types.Where(type => !type.Hidden).Select(type => type.Type).ShouldBe(["story"]);
        page.Types.Where(type => type.Hidden).Select(type => type.Type).ShouldBe(["bug", "spike"]);
        (calibration.ForecastCount - page.Types.Sum(type => type.ForecastCount ?? 0)).ShouldBe(5);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task ByType_AForecastWithoutAType_IsNeverListed_AndIsProtectedLikeASmallGroup()
    {
        var scene = new Scene();
        scene.Queries.Resolved = [.. Of("story", 6, Ann, Ben, Cat), .. Of("bug", 3, Ann, Ben, Cat), .. Of(null, 1, Dan)];

        var page = (await scene.ByType(scene.Developer)).Value;

        page.Types.Select(type => (type.Type, type.Hidden)).ShouldBe([("story", false), ("bug", true)]);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task ByType_WhateverTheData_WhatIsLeftAfterTheShownTypesIsNothingOrAGroupOfItsOwn()
    {
        var authors = new[] { Ann, Ben, Cat, Dan };
        var random = new Random(18);
        for (var round = 0; round < 300; round++)
        {
            var scene = new Scene();
            var rows = Enumerable.Range(0, random.Next(1, 25))
                .Select(_ => Resolved(authors[random.Next(random.Next(1, 5))], random.Next(1, 900), $"type{random.Next(5)}", random.Next(6, 9)))
                .ToList();
            scene.Queries.Resolved = rows;

            var calibration = (await scene.Calibration(scene.Developer)).Value;
            var page = (await scene.ByType(scene.Developer)).Value;

            var shownMonths = rows.GroupBy(row => row.CreatedAt.Month).Where(month => month.Select(row => row.AuthorId).Distinct().Count() >= 3)
                .SelectMany(month => month).ToList();
            var shownTypes = page.Types.Where(type => !type.Hidden).Select(type => type.Type).ToHashSet();
            var left = shownMonths.Where(row => !shownTypes.Contains(row.IssueType!)).ToList();

            (calibration.ForecastCount ?? 0).ShouldBe(shownMonths.Count, $"round {round}");
            (left.Count == 0 || left.Select(row => row.AuthorId).Distinct().Count() >= 3).ShouldBeTrue($"round {round}: {left.Count} left");
            foreach (var type in page.Types.Where(type => !type.Hidden))
            {
                var group = shownMonths.Where(row => row.IssueType == type.Type).ToList();
                group.Select(row => row.AuthorId).Distinct().Count().ShouldBeGreaterThanOrEqualTo(3, $"round {round}");
                type.ForecastCount.ShouldBe(group.Count, $"round {round}");
            }
        }
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task ByType_EmptyAndAllHidden()
    {
        var scene = new Scene();
        var empty = (await scene.ByType(scene.Developer)).Value;
        empty.Status.ShouldBe(AnalyticsStatus.NoData);
        empty.Types.ShouldBeEmpty();

        // The month has three authors, no type has.
        scene.Queries.Resolved = [.. Of("story", 2, Ann), .. Of("bug", 2, Ben), .. Of("task", 2, Cat)];
        var hidden = (await scene.ByType(scene.Developer)).Value;
        hidden.Status.ShouldBe(AnalyticsStatus.Hidden);
        hidden.HiddenReason.ShouldBe(AnalyticsHiddenReason.SmallGroup);
        hidden.Types.ShouldAllBe(type => type.Hidden && type.ForecastCount == null);

        // No month has three authors: not even the names of the types are told.
        scene.Queries.Resolved = [.. Of("story", 2, Ann)];
        var closed = (await scene.ByType(scene.Developer)).Value;
        closed.Status.ShouldBe(AnalyticsStatus.Hidden);
        closed.Types.ShouldBeEmpty();
        closed.HiddenMonthCount.ShouldBe(1);
    }

    // ---- data coverage

    private static IssueTime[] Times(string type, Guid[] people, params int[] minutes)
        => [.. minutes.Select((value, i) => new IssueTime(type, value, people[i % people.Length]))];

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task DataCoverage_Empty_IsNoData()
    {
        var scene = new Scene();

        var page = (await scene.Coverage(scene.TeamLead)).Value;

        page.Status.ShouldBe(AnalyticsStatus.NoData);
        page.Types.ShouldBeEmpty();
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task DataCoverage_GivesTheMedianTheQuartilesAndTheSharesOfRefusals()
    {
        var scene = new Scene();
        scene.Queries.IssueTimes =
        [
            .. Times("story", [Ann, Ben, Cat], 50, 10, 40, 20, 30),
            .. Times("bug", [Ann, Ben], 60, 70),
        ];
        scene.Queries.Outcomes =
        [
            new("story", Ann, ForecastStatus.Ok, null),
            new("story", Ben, ForecastStatus.Ok, null),
            new("story", Cat, ForecastStatus.Abstained, AbstainReason.NoSimilar),
            new("story", Ann, ForecastStatus.Abstained, AbstainReason.SpreadTooLarge),
            new("bug", Ann, ForecastStatus.Abstained, AbstainReason.TooFewIssues),
            new("epic", Ann, ForecastStatus.Abstained, AbstainReason.NoHistory),
            new("spike", Ann, ForecastStatus.Abstained, AbstainReason.NoHistory),
            new("spike", Ben, ForecastStatus.Abstained, AbstainReason.NoHistory),
            new("spike", Cat, ForecastStatus.Abstained, AbstainReason.NoHistory),
        ];

        var page = (await scene.Coverage(scene.TeamLead)).Value;

        page.Status.ShouldBe(AnalyticsStatus.Ok);
        // "epic" is known only from the forecasts of one person: its name is not told. "spike" has enough authors and no history.
        page.Types.Select(type => (type.Type, type.EligibleCount)).ShouldBe([("story", 5), ("bug", 2), ("spike", 0)]);

        var story = page.Types[0];
        story.Time.ShouldBe(new TimeSpreadDto(false, null, 30, 20, 40, 20));
        story.Forecasts.ForecastCount.ShouldBe(4);
        story.Forecasts.RefusedShare.ShouldBe(0.5);
        story.Forecasts.Reasons.Select(reason => (reason.Reason, reason.Share)).ShouldBe(
        [
            (AbstainReason.NoHistory, 0), (AbstainReason.NoSimilar, 0.25), (AbstainReason.TooFewIssues, 0), (AbstainReason.SpreadTooLarge, 0.25),
        ]);

        var bug = page.Types[1];
        bug.Time.ShouldBe(new TimeSpreadDto(true, AnalyticsHiddenReason.SmallGroup, null, null, null, null));
        bug.Forecasts.Hidden.ShouldBeTrue();
        bug.Forecasts.HiddenReason.ShouldBe(AnalyticsHiddenReason.SmallGroup);
        bug.Forecasts.ForecastCount.ShouldBeNull();
        bug.Forecasts.RefusedShare.ShouldBeNull();
        bug.Forecasts.Reasons.ShouldBeEmpty();

        var spike = page.Types[2];
        spike.Time.ShouldBe(new TimeSpreadDto(false, null, null, null, null, null));
        spike.Forecasts.RefusedShare.ShouldBe(1.0);

        var json = JsonSerializer.Serialize(page);
        foreach (var person in new[] { Ann, Ben, Cat })
        {
            json.ShouldNotContain(person.ToString());
        }
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task DataCoverage_ATypeWithoutForecasts_SaysSo()
    {
        var scene = new Scene();
        scene.Queries.IssueTimes = Times("story", [Ann, Ben, Cat], 10, 20, 30);

        var forecasts = (await scene.Coverage(scene.TeamLead)).Value.Types.Single().Forecasts;

        forecasts.Hidden.ShouldBeFalse();
        forecasts.ForecastCount.ShouldBe(0);
        forecasts.RefusedShare.ShouldBeNull();
        forecasts.Reasons.ShouldBeEmpty();
    }

    // ---- system against human

    private const int Estimate = 150;

    private static HistoricalIssue Completed(int number, int minutes, int? estimate = Estimate, TargetSource source = TargetSource.Worklog)
        => new(
            Guid.Parse($"0199a000-0000-7000-8000-{number:x12}"),
            $"DEMO-{number}",
            "story",
            new HashSet<string> { "export" },
            new HashSet<string> { "export" },
            ["export", "download", "csv"],
            null,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(number),
            minutes,
            estimate,
            source);

    // The same words everywhere and one cluster: the analogs of an issue are all the issues completed before it.
    private static Scene Backtest(List<HistoricalIssue> issues, params Guid[] people)
    {
        var scene = new Scene();
        scene.Project.ChangeForecastParameters(scene.Project.ForecastParameters with { NCl = 1000 }, scene.World.Time.GetUtcNow());
        scene.History.Snapshot = new HistorySnapshot(scene.Project.Id, 1, issues);
        for (var i = 0; i < issues.Count && people.Length > 0; i++)
        {
            scene.Queries.PrimaryPersons[issues[i].Id] = people[i % people.Length];
        }

        return scene;
    }

    private static double MedianOf(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    // percentile_cont(0.5) of whole minutes, rounded half away from zero, as the engine makes P50.
    private static int P50Of(IEnumerable<int> minutes)
        => (int)Math.Round(MedianOf(minutes.Select(value => (double)value)), MidpointRounding.AwayFromZero);

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task SystemVsHuman_ComparesTheP50OfTheBacktestWithTheEstimate()
    {
        int[] minutes = [100, 110, 120, 130, 140, 150, 160, 170, 180, 190, 100, 200];
        var issues = minutes.Select((value, i) => Completed(i + 1, value)).ToList();
        var scene = Backtest(issues, Ann, Ben, Cat);

        var page = (await scene.SystemVsHuman(scene.TeamLead)).Value;

        // The first five have fewer than nMin = 5 analogs before them; the rest are forecast from everything earlier.
        var compared = Enumerable.Range(5, minutes.Length - 5)
            .Select(i => (P50: P50Of(minutes.Take(i)), Actual: minutes[i]))
            .ToList();
        page.Status.ShouldBe(AnalyticsStatus.Ok);
        page.HiddenReason.ShouldBeNull();
        page.SampleSize.ShouldBe(12);
        page.N.ShouldBe(compared.Count);
        page.Refused.ShouldBe(5);
        page.SystemMedianRelativeError!.Value.ShouldBe(MedianOf(compared.Select(pair => Math.Abs(pair.P50 - pair.Actual) / (double)pair.Actual)), 1e-12);
        page.HumanMedianRelativeError!.Value.ShouldBe(MedianOf(compared.Select(pair => Math.Abs(Estimate - pair.Actual) / (double)pair.Actual)), 1e-12);
        page.SystemCloserShare!.Value.ShouldBe(
            (double)compared.Count(pair => Math.Abs(pair.P50 - pair.Actual) < Math.Abs(Estimate - pair.Actual)) / compared.Count, 1e-12);
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task SystemVsHuman_TakesOnlyIssuesWithALoggedTimeAndAnEstimate()
    {
        var issues = Enumerable.Range(1, 10).Select(i => Completed(i, 100 + i))
            .Append(Completed(11, 100, estimate: null))
            .Append(Completed(12, 100, estimate: 0))
            .Append(Completed(13, 100, estimate: 100, source: TargetSource.Estimate))
            .ToList();
        var scene = Backtest(issues, Ann, Ben, Cat);

        var page = (await scene.SystemVsHuman(scene.TeamLead)).Value;

        page.SampleSize.ShouldBe(10);
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task SystemVsHuman_TakesTheLatest200()
    {
        var issues = Enumerable.Range(1, 230).Select(i => Completed(i, 100 + (i % 7))).ToList();
        var scene = Backtest(issues, Ann, Ben, Cat);

        var page = (await scene.SystemVsHuman(scene.TeamLead)).Value;

        // The oldest thirty are not asked about, so every one asked has analogs.
        page.SampleSize.ShouldBe(200);
        page.N.ShouldBe(200);
        page.Refused.ShouldBe(0);
    }

    [Trait("UC", "UC-06")]
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(4, 0, 0)]
    [InlineData(9, 4, 5)]
    public async Task SystemVsHuman_FewerThanFiveCompared_IsInsufficientData(int count, int compared, int refused)
    {
        var issues = Enumerable.Range(1, count).Select(i => Completed(i, 100 + i)).ToList();
        var scene = Backtest(issues, Ann, Ben, Cat);

        var page = (await scene.SystemVsHuman(scene.TeamLead)).Value;

        page.Status.ShouldBe(AnalyticsStatus.InsufficientData);
        page.N.ShouldBe(compared);
        page.Refused.ShouldBe(refused);
        page.SampleSize.ShouldBe(count);
        page.SystemMedianRelativeError.ShouldBeNull();
        page.HumanMedianRelativeError.ShouldBeNull();
        page.SystemCloserShare.ShouldBeNull();
        page.MinSamples.ShouldBe(5);
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task SystemVsHuman_TheIssuesOfTwoPeople_AreHidden_WithEveryNumberNull()
    {
        var issues = Enumerable.Range(1, 20).Select(i => Completed(i, 100 + i)).ToList();
        var scene = Backtest(issues, Ann, Ben);

        var page = (await scene.SystemVsHuman(scene.TeamLead)).Value;

        page.ShouldBe(new SystemVsHumanDto(AnalyticsStatus.Hidden, AnalyticsHiddenReason.SmallGroup, 5, 3, null, null, null, null, null, null));
    }

    // ---- who may see what

    [Trait("UC", "UC-06")]
    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Visibility_MembersSeeTheForecastPages_OnlyTheLeadSeesTheTeamOnes_AStrangerSeesNoProject()
    {
        var scene = new Scene();
        var stranger = Guid.NewGuid();

        foreach (var member in new[] { scene.Developer, scene.TeamLead })
        {
            (await scene.Calibration(member)).IsSuccess.ShouldBeTrue();
            (await scene.ByType(member)).IsSuccess.ShouldBeTrue();
        }

        (await scene.Coverage(scene.TeamLead)).IsSuccess.ShouldBeTrue();
        (await scene.SystemVsHuman(scene.TeamLead)).IsSuccess.ShouldBeTrue();
        foreach (var refused in new[] { (await scene.Coverage(scene.Developer)).Error, (await scene.SystemVsHuman(scene.Developer)).Error })
        {
            refused!.Code.ShouldBe("project.team_lead_required");
            refused.Type.ShouldBe(ErrorType.Forbidden);
        }

        foreach (var error in new[]
                 {
                     (await scene.Calibration(stranger)).Error,
                     (await scene.ByType(stranger)).Error,
                     (await scene.SystemVsHuman(stranger)).Error,
                     (await scene.Coverage(stranger)).Error,
                 })
        {
            error!.Code.ShouldBe("project.not_found");
        }
    }
}
