using System.Globalization;
using System.Text.Json;
using Planner.Application.Abstractions.Persistence;
using Planner.Application.Common;
using Planner.Application.Features.Analytics;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Projects;

namespace Planner.Application.UnitTests.Features;

/// <summary>
/// Plan 10, 10.5-10.7: the personal profile (its owner only) and the two anonymous pages, which hide every group that is too small.
/// The numbers themselves are computed by SQL and are checked against an independent calculation in the integration tests; here the
/// rules of the use cases are checked with ports that return what the test says.
/// </summary>
public class AnalyticsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Scene
    {
        public Scene()
        {
            World = new TrackerWorld();
            Project = World.AddProject(World.AddConnection());
            Queries = new FakeAccuracyQueries();
            Developer = World.AddUserAsMember(Project, "dev@example.com", ProjectRole.Developer, "Dana");

            // These tests are about the floor of 3; the default of the project (5) has its own test.
            SetGroupSize(3);
        }

        public TrackerWorld World { get; }

        public Project Project { get; }

        public FakeAccuracyQueries Queries { get; }

        public Abstractions.Security.UserInfo Developer { get; }

        public Guid TeamLead => World.UserId;

        public FakeHistoryProvider History { get; } = new();

        public FakeProjectAccess AccessOf(Guid userId) => new(new FakeCurrentUser(userId), World.Projects);

        public GetMyAccuracyHandler Accuracy(Guid userId) => new(AccessOf(userId), new FakeCurrentUser(userId), Queries);

        public GetTrustHandler Trust(Guid userId) => new(AccessOf(userId), World.ProjectQueries, Queries, World.Time, History, new HistoricalCoverageCalculator(new FakeModelProvider(), new Planner.Domain.Forecasting.Engines.ClusterForecastEngine()));

        public GetEstimationAnalyticsHandler Estimation(Guid userId) => new(AccessOf(userId), World.ProjectQueries, Queries);

        public void SetGroupSize(int kMinGroup)
            => Project.ChangeForecastParameters(Project.ForecastParameters with { KMinGroup = kMinGroup }, World.Time.GetUtcNow());
    }

    // ---- The personal profile ---------------------------------------------------------------------------------------------

    [Trait("UC", "UC-05")]
    [Fact]
    public void AccuracyQuery_HasNoWayToNameAUser()
        => typeof(GetMyAccuracyQuery).GetProperties().Select(property => property.Name).ShouldBe(["ProjectId"]);

    [Trait("UC", "UC-05")]
    [Fact]
    public async Task Accuracy_AsksEverythingAboutTheCaller_TakenFromTheToken()
    {
        var scene = new Scene();
        scene.Queries.Linked = true;

        await scene.Accuracy(scene.Developer.Id).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        scene.Queries.UsersAsked.Distinct().ShouldBe([scene.Developer.Id]);
        scene.Queries.UsersAsked.Count.ShouldBe(3);
    }

    [Trait("UC", "UC-05")]
    [Fact]
    public async Task Accuracy_ATeamLead_GetsTheirOwnNumbers_NotADevelopersOrAnyoneElses()
    {
        var scene = new Scene();
        scene.Queries.Linked = true;

        await scene.Accuracy(scene.TeamLead).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        scene.Queries.UsersAsked.Distinct().ShouldBe([scene.TeamLead]);
    }

    [Trait("UC", "UC-05")]
    [Fact]
    public async Task Accuracy_Stranger_IsProjectNotFound_AndNothingIsAsked()
    {
        var scene = new Scene();

        var result = await scene.Accuracy(Guid.NewGuid()).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        result.Error!.Code.ShouldBe("project.not_found");
        scene.Queries.UsersAsked.ShouldBeEmpty();
    }

    [Trait("UC", "UC-05")]
    [Theory]
    [InlineData(null)]
    public async Task AccuracyValidator_MissingProject_IsRequired(Guid? projectId)
    {
        var result = await new GetMyAccuracyValidator().ValidateAsync(new GetMyAccuracyQuery(projectId), Ct);

        result.Errors.Single().ErrorCode.ShouldBe("required");
        (await new GetMyAccuracyValidator().ValidateAsync(new GetMyAccuracyQuery(Guid.Empty), Ct)).Errors.Single().ErrorCode.ShouldBe("required");
    }

    [Trait("UC", "UC-05")]
    [Fact]
    public async Task Accuracy_NotLinked_HasNoEstimateNumbers_ButForecastsAreStillCounted()
    {
        var scene = new Scene();
        scene.Queries.Linked = false;
        scene.Queries.Forecasts = new ForecastSample(8, 6, 1.1);

        var result = await scene.Accuracy(scene.Developer.Id).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        result.Value.Estimates.ShouldBe(new AccuracyEstimatesDto(AccuracyStatus.NotLinked, null, null, null, null));
        result.Value.Forecasts.Status.ShouldBe(AccuracyStatus.Ok);
        result.Value.MinSamples.ShouldBe(5);
        result.Value.Factor.ShouldBe(1.5m);
    }

    [Trait("UC", "UC-05")]
    [Fact]
    public async Task Accuracy_FewerThanFiveSamples_IsInsufficientData_WithoutNumbers()
    {
        var scene = new Scene();
        scene.Queries.Linked = true;
        scene.Queries.Estimates = new EstimateSample(4, 1.2, 3, 3);
        scene.Queries.Forecasts = new ForecastSample(4, 2, 1.0);

        var result = await scene.Accuracy(scene.Developer.Id).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        result.Value.Estimates.ShouldBe(new AccuracyEstimatesDto(AccuracyStatus.InsufficientData, null, null, null, null));
        result.Value.Forecasts.ShouldBe(new AccuracyForecastsDto(AccuracyStatus.InsufficientData, null, null, 0.7, null, 0));
    }

    [Trait("UC", "UC-05")]
    [Fact]
    public async Task Accuracy_FiveSamples_AreEnough_AndTheSharesAreCountsOverTheSample()
    {
        var scene = new Scene();
        scene.Queries.Linked = true;
        scene.Queries.Estimates = new EstimateSample(5, 1.18, 3, 3);
        scene.Queries.Forecasts = new ForecastSample(5, 4, 1.05);

        var result = await scene.Accuracy(scene.Developer.Id).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        result.Value.Estimates.ShouldBe(new AccuracyEstimatesDto(AccuracyStatus.Ok, 5, 1.18, 0.6, 0.6));
        result.Value.Forecasts.ShouldBe(new AccuracyForecastsDto(AccuracyStatus.Ok, 5, 0.8, 0.7, 1.05, 0));
    }

    [Trait("UC", "UC-05")]
    [Fact]
    public async Task Accuracy_Points_AreTheCallersOwn_AndOnlyWhenTheForecastsAreShown()
    {
        var scene = new Scene();
        scene.Queries.Points = [new AccuracyPointDto(100, 200, 400, 250)];
        scene.Queries.Forecasts = new ForecastSample(4, 2, 1.0);

        var few = await scene.Accuracy(scene.Developer.Id).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        few.Value.Points.ShouldBeEmpty();

        scene.Queries.Forecasts = new ForecastSample(5, 4, 1.0);
        scene.Queries.UsersAsked.Clear();
        var enough = await scene.Accuracy(scene.Developer.Id).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        enough.Value.Points.ShouldBe([new AccuracyPointDto(100, 200, 400, 250)]);
        scene.Queries.UsersAsked.Distinct().ShouldBe([scene.Developer.Id]);
    }

    [Trait("UC", "UC-05")]
    [Fact]
    public async Task Accuracy_AnswerHasNoPersonalIdentifiers()
    {
        var scene = new Scene();
        scene.Queries.Linked = true;
        scene.Queries.Estimates = new EstimateSample(9, 1.0, 9, 9);
        scene.Queries.Forecasts = new ForecastSample(9, 9, 1.0);

        var result = await scene.Accuracy(scene.Developer.Id).HandleAsync(new GetMyAccuracyQuery(scene.Project.Id), Ct);

        var json = JsonSerializer.Serialize(result.Value);
        json.ShouldNotContain(scene.Developer.Id.ToString());
        json.ToLowerInvariant().ShouldNotContain("account");
        json.ToLowerInvariant().ShouldNotContain("person");
    }

    // ---- "Can I trust it" ---------------------------------------------------------------------------------------------------

    [Trait("UC", "UC-07")]
    [Fact]
    public void GroupSize_IsTheProjectSettingButNeverBelowThree()
    {
        AnalyticsRules.GroupSize(1).ShouldBe(3);
        AnalyticsRules.GroupSize(3).ShouldBe(3);
        AnalyticsRules.GroupSize(7).ShouldBe(7);
    }

    [Trait("UC", "UC-07")]
    [Theory]
    [InlineData("2026-11-05T10:00:00Z", 6, "2026-06-01T00:00:00Z")]
    [InlineData("2026-11-05T10:00:00Z", 1, "2026-11-01T00:00:00Z")]
    [InlineData("2026-02-10T10:00:00Z", 3, "2025-12-01T00:00:00Z")]
    [InlineData("2026-01-31T23:59:59Z", 24, "2024-02-01T00:00:00Z")]
    [InlineData("2026-03-01T00:00:00+02:00", 1, "2026-02-01T00:00:00Z")]
    public void Window_StartsOnTheFirstOfTheOldestMonth_InUtc_CountingTheCurrentOne(string now, int months, string expected)
        => GetTrustHandler.FirstDayOfWindow(DateTimeOffset.Parse(now, CultureInfo.InvariantCulture), months)
            .ShouldBe(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture));

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_AsksForTheWindowUpToNow_SixMonthsByDefault()
    {
        var scene = new Scene();

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, null), Ct);

        result.Value.WindowMonths.ShouldBe(6);
        scene.Queries.TrustFrom.ShouldBe(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        scene.Queries.TrustTo.ShouldBe(scene.World.Time.GetUtcNow());
    }

    [Trait("UC", "UC-07")]
    [Fact]
    [Trait("Plan", "20")]
    public async Task Trust_TheCheckOnRecentIssues_UsesTheFeaturesAtCreation()
    {
        var scene = new Scene();

        (await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, null), Ct)).IsSuccess.ShouldBeTrue();

        scene.History.Variants.ShouldBe([Planner.Domain.Forecasting.Model.FeatureVariant.Creation]);
    }

    [Trait("UC", "UC-07")]
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(24, false)]
    [InlineData(25, true)]
    public async Task TrustValidator_MonthsBetweenOneAndTwentyFour(int months, bool rejected)
    {
        var result = await new GetTrustValidator().ValidateAsync(new GetTrustQuery(Guid.NewGuid(), months), Ct);

        result.IsValid.ShouldBe(!rejected);
        if (rejected)
        {
            result.Errors.Single().ErrorCode.ShouldBe("out_of_range");
        }
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_GroupOfTwoAuthors_IsHidden_AndEveryNumberIsNull()
    {
        var scene = new Scene();
        scene.Queries.TrustRows =
        [
            // The whole-window row is made of the shown month only: that is what the query returns.
            new TrustGroupRow(null, 7, 4, 5, 1.02),
            new TrustGroupRow("2026-10", 7, 4, 5, 1.02),
            new TrustGroupRow("2026-09", 2, 2, 1, 0.9),
        ];

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct);

        var hidden = result.Value.Months.Single(month => month.Month == "2026-09");
        hidden.ShouldBe(new TrustMonthDto("2026-09", null, null, true, false, null, null));
        var shown = result.Value.Months.Single(month => month.Month == "2026-10");
        shown.ShouldBe(new TrustMonthDto("2026-10", 7, 4, false, false, 5.0 / 7, 1.02));
        result.Value.Overall.ShouldBe(new TrustGroupDto(7, 4, false, false, 5.0 / 7, 1.02));
        result.Value.OverallExcludesHiddenGroups.ShouldBeTrue();
        result.Value.HiddenGroupCount.ShouldBe(1);
        result.Value.MinAuthors.ShouldBe(3);
        result.Value.NominalCoverage.ShouldBe(0.7);
        scene.Queries.TrustMinAuthors.ShouldBe(3, "the bar goes down to the SQL, which leaves the hidden months out of the whole window");
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_NothingHidden_DoesNotSayThatSomethingWasLeftOut()
    {
        var scene = new Scene();
        scene.Queries.TrustRows = [new TrustGroupRow(null, 7, 4, 5, 1.0), new TrustGroupRow("2026-10", 7, 4, 5, 1.0)];

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct);

        result.Value.OverallExcludesHiddenGroups.ShouldBeFalse();
        result.Value.HiddenGroupCount.ShouldBe(0);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_EveryMonthHidden_LeavesAnEmptyOverall_AndCountsThem()
    {
        var scene = new Scene();
        scene.Queries.TrustRows =
        [
            new TrustGroupRow(null, 0, 0, 0, null),
            new TrustGroupRow("2026-09", 2, 2, 1, 0.9),
            new TrustGroupRow("2026-10", 5, 1, 3, 1.0),
        ];

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct);

        result.Value.Overall.ShouldBe(new TrustGroupDto(0, 0, false, true, null, null));
        result.Value.OverallExcludesHiddenGroups.ShouldBeTrue();
        result.Value.HiddenGroupCount.ShouldBe(2);
        result.Value.Months.ShouldAllBe(month => month.Hidden && month.ForecastCount == null && month.AuthorCount == null);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_ExactlyKAuthors_IsShown_OneLessIsNot()
    {
        var scene = new Scene();
        scene.SetGroupSize(4);
        scene.Queries.TrustRows =
        [
            new TrustGroupRow(null, 10, 4, 5, 1.0),
            new TrustGroupRow("2026-10", 10, 4, 5, 1.0),
            new TrustGroupRow("2026-09", 10, 3, 5, 1.0),
        ];

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct);

        result.Value.MinAuthors.ShouldBe(4);
        result.Value.Months.Single(month => month.Month == "2026-10").Hidden.ShouldBeFalse();
        result.Value.Months.Single(month => month.Month == "2026-09").Hidden.ShouldBeTrue();
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_FewForecastsFromEnoughAuthors_IsLowData_ButShown()
    {
        var scene = new Scene();
        scene.Queries.TrustRows =
        [
            new TrustGroupRow(null, 4, 3, 2, 1.1),
            new TrustGroupRow("2026-10", 4, 3, 2, 1.1),
        ];

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct);

        result.Value.Overall.ShouldBe(new TrustGroupDto(4, 3, false, true, 0.5, 1.1));
        result.Value.Months.Single().LowData.ShouldBeTrue();
        result.Value.Months.Single().Hidden.ShouldBeFalse();
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_Empty_HasNoMonths_AndAnEmptyOverall()
    {
        var scene = new Scene();

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct);

        result.Value.Months.ShouldBeEmpty();
        result.Value.Overall.ShouldBe(new TrustGroupDto(0, 0, false, true, null, null));
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_MonthsAreInChronologicalOrder()
    {
        var scene = new Scene();
        scene.Queries.TrustRows =
        [
            new TrustGroupRow("2026-10", 5, 3, 3, 1.0),
            new TrustGroupRow(null, 15, 3, 9, 1.0),
            new TrustGroupRow("2026-08", 5, 3, 3, 1.0),
            new TrustGroupRow("2026-09", 5, 3, 3, 1.0),
        ];

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct);

        result.Value.Months.Select(month => month.Month).ShouldBe(["2026-08", "2026-09", "2026-10"]);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_AnyMemberMayRead_AStrangerMayNot()
    {
        var scene = new Scene();

        (await scene.Trust(scene.TeamLead).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct)).IsSuccess.ShouldBeTrue();
        (await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct)).IsSuccess.ShouldBeTrue();
        (await scene.Trust(Guid.NewGuid()).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct)).Error!.Code.ShouldBe("project.not_found");
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_AnswerNamesNoOneAndNoIssue()
    {
        var scene = new Scene();
        scene.Queries.TrustRows = [new TrustGroupRow(null, 9, 4, 6, 1.0), new TrustGroupRow("2026-10", 9, 4, 6, 1.0)];

        var result = await scene.Trust(scene.Developer.Id).HandleAsync(new GetTrustQuery(scene.Project.Id, 6), Ct);

        var names = typeof(TrustDto).GetProperties().Concat(typeof(TrustGroupDto).GetProperties()).Concat(typeof(TrustMonthDto).GetProperties())
            .Select(property => property.Name.ToLowerInvariant()).ToArray();
        names.ShouldNotContain(name => name.Contains("user") || name.Contains("key") || name.Contains("created") || name.Contains("email"));
        names.ShouldContain("authorcount");
        JsonSerializer.Serialize(result.Value).ShouldNotContain(scene.Developer.Id.ToString());
    }

    // ---- Team analytics ---------------------------------------------------------------------------------------------------

    [Trait("UC", "UC-06")]
    [Theory]
    [InlineData("type", EstimationGrouping.Type)]
    [InlineData("component", EstimationGrouping.Component)]
    public async Task Estimation_GroupsByTheRequestedField(string groupBy, EstimationGrouping expected)
    {
        var scene = new Scene();

        var result = await scene.Estimation(scene.TeamLead).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, groupBy), Ct);

        result.Value.GroupBy.ShouldBe(groupBy);
        scene.Queries.Grouping.ShouldBe(expected);
    }

    [Trait("UC", "UC-06")]
    [Theory]
    [InlineData("foo", "invalid")]
    [InlineData("Type", "invalid")]
    [InlineData("", "required")]
    [InlineData(null, "required")]
    public async Task EstimationValidator_OnlyTypeAndComponent(string? groupBy, string code)
    {
        var result = await new GetEstimationAnalyticsValidator().ValidateAsync(new GetEstimationAnalyticsQuery(Guid.NewGuid(), groupBy), Ct);

        result.Errors.Single().ErrorCode.ShouldBe(code);
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task Estimation_Developer_IsForbidden()
    {
        var scene = new Scene();

        var result = await scene.Estimation(scene.Developer.Id).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, "type"), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Forbidden);
        scene.Queries.Grouping.ShouldBeNull();
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task Estimation_GroupOfTwoPeople_IsHidden_WithNoNumberAtAll_TheCountsIncluded()
    {
        var scene = new Scene();
        scene.Queries.EstimationRows =
        [
            new EstimationGroupRow("export", 54, 5, 1.12, 32, 0),
            new EstimationGroupRow("legacy", 40, 2, 1.5, 20, 0),
            new EstimationGroupRow("solo", 12, 1, 1.0, 12, 0),
        ];

        var result = await scene.Estimation(scene.TeamLead).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, "component"), Ct);

        result.Value.Groups.Single(group => group.Value == "legacy").ShouldBe(new EstimationGroupDto("legacy", true, null, null, null, null, null, null, null));
        result.Value.Groups.Single(group => group.Value == "solo").ShouldBe(new EstimationGroupDto("solo", true, null, null, null, null, null, null, null));
        result.Value.Groups.Single(group => group.Value == "export").ShouldBe(new EstimationGroupDto("export", false, false, 54, 5, 1.12, 32.0 / 54, 0.0, false));
        result.Value.MinPersons.ShouldBe(3);
        result.Value.Factor.ShouldBe(1.5m);
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task Estimation_ExactlyKPeople_IsShown_UsesTheProjectsSetting()
    {
        var scene = new Scene();
        scene.SetGroupSize(5);
        scene.Queries.EstimationRows = [new EstimationGroupRow("a", 10, 5, 1.0, 5, 0), new EstimationGroupRow("b", 10, 4, 1.0, 5, 0)];

        var result = await scene.Estimation(scene.TeamLead).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, "type"), Ct);

        result.Value.MinPersons.ShouldBe(5);
        result.Value.Groups.Single(group => group.Value == "a").Hidden.ShouldBeFalse();
        result.Value.Groups.Single(group => group.Value == "b").Hidden.ShouldBeTrue();
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task Estimation_FewIssues_IsLowData_ButShownWhenEnoughPeople()
    {
        var scene = new Scene();
        scene.Queries.EstimationRows = [new EstimationGroupRow("small", 4, 3, 1.0, 2, 0)];

        var result = await scene.Estimation(scene.TeamLead).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, "type"), Ct);

        result.Value.Groups.Single().ShouldBe(new EstimationGroupDto("small", false, true, 4, 3, 1.0, 0.5, 0.0, false));
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task Estimation_Order_ShownByIssueCountThenName_HiddenLastByName()
    {
        var scene = new Scene();
        scene.Queries.EstimationRows =
        [
            new EstimationGroupRow("zeta", 10, 3, 1.0, 5, 0),
            new EstimationGroupRow("hidden-b", 99, 1, 1.0, 5, 0),
            new EstimationGroupRow("alpha", 10, 3, 1.0, 5, 0),
            new EstimationGroupRow("big", 50, 4, 1.0, 5, 0),
            new EstimationGroupRow("hidden-a", 77, 2, 1.0, 5, 0),
        ];

        var result = await scene.Estimation(scene.TeamLead).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, "type"), Ct);

        result.Value.Groups.Select(group => group.Value).ShouldBe(["big", "alpha", "zeta", "hidden-a", "hidden-b"]);
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task Estimation_Empty_IsAnEmptyList()
    {
        var scene = new Scene();

        var result = await scene.Estimation(scene.TeamLead).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, "type"), Ct);

        result.Value.Groups.ShouldBeEmpty();
    }

    [Trait("UC", "UC-06")]
    [Fact]
    public void Estimation_AnswerCannotNamePeople()
    {
        var names = typeof(EstimationAnalyticsDto).GetProperties().Concat(typeof(EstimationGroupDto).GetProperties())
            .Select(property => property.Name.ToLowerInvariant()).ToArray();

        names.ShouldNotContain(name => name.Contains("user") || name.Contains("account") || name.Contains("assignee"));
        names.ShouldContain("personcount");
    }

    // ---- plan 14: overrun share, systematic underestimation --------------------------------------------------------------

    [Trait("UC", "UC-06")]
    [Theory]
    [InlineData(10, 1.2, 6, true)]
    [InlineData(9, 1.5, 9, false)]
    [InlineData(10, 1.19, 10, false)]
    [InlineData(10, 1.2, 5, false)]
    [InlineData(25, 1.8, 20, true)]
    public void SystematicUnderestimation_NeedsTenIssues_AMedianOfOnePointTwo_AndSixtyPercentOverruns(int n, double median, int overruns, bool expected)
        => AnalyticsRules.IsSystematicUnderestimation(n, median, overruns).ShouldBe(expected);

    [Trait("UC", "UC-06")]
    [Fact]
    public void SystematicUnderestimation_WithoutAMedian_IsFalse()
        => AnalyticsRules.IsSystematicUnderestimation(20, null, 20).ShouldBeFalse();

    [Trait("UC", "UC-06")]
    [Fact]
    public async Task Estimation_GroupsAndTheTeamCarryTheFlag_AHiddenGroupAndASmallTeamCarryNone()
    {
        var scene = new Scene();
        scene.Queries.EstimationRows =
        [
            new EstimationGroupRow("late", 12, 4, 1.4, 6, 9),
            new EstimationGroupRow("fine", 12, 4, 1.0, 11, 2),
            new EstimationGroupRow("secret", 30, 1, 2.0, 0, 30),
        ];
        scene.Queries.TeamRow = new EstimationGroupRow(string.Empty, 54, 5, 1.3, 20, 41);

        var result = (await scene.Estimation(scene.TeamLead).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, "type"), Ct)).Value;

        result.Groups.Single(g => g.Value == "late").SystematicUnderestimation.ShouldBe(true);
        result.Groups.Single(g => g.Value == "late").OverrunShare.ShouldBe(0.75);
        result.Groups.Single(g => g.Value == "fine").SystematicUnderestimation.ShouldBe(false);
        result.Groups.Single(g => g.Value == "secret").SystematicUnderestimation.ShouldBeNull();
        result.SystematicUnderestimation.ShouldBe(true);

        scene.Queries.TeamRow = new EstimationGroupRow(string.Empty, 54, 2, 1.3, 20, 41);
        (await scene.Estimation(scene.TeamLead).HandleAsync(new GetEstimationAnalyticsQuery(scene.Project.Id, "type"), Ct)).Value.SystematicUnderestimation.ShouldBeNull();
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public async Task Trust_WithTooLittleHistory_SaysInsufficientDataForTheCoverage()
    {
        var scene = new Scene();

        var result = await scene.Trust(scene.TeamLead).HandleAsync(new GetTrustQuery(scene.Project.Id, null), Ct);

        result.Value.HistoricalCoverage.Status.ShouldBe(HistoricalCoverageStatus.InsufficientData);
        result.Value.HistoricalCoverage.Coverage.ShouldBeNull();
        result.Value.HistoricalCoverage.Nominal.ShouldBe(0.7);
    }

    [Trait("UC", "UC-07")]
    [Fact]
    public void TheDefaultGroupSize_IsFive_AndTheFloorStaysThree()
    {
        Planner.Domain.Projects.ForecastParameters.Default.KMinGroup.ShouldBe(5);
        AnalyticsRules.MinGroupFloor.ShouldBe(3);
        AnalyticsRules.GroupSize(5).ShouldBe(5);
        AnalyticsRules.GroupSize(3).ShouldBe(3);
    }
}
