using System.Text.Json;

namespace Planner.WebApi.IntegrationTests.Feedback;

/// <summary>Plan 10, test 14: the operations of the feedback loop in <c>openapi/planner.v1.json</c>, the contract for the frontend.</summary>
public class FeedbackContractTests
{
    private static readonly Lazy<JsonDocument> Document = new(() => JsonDocument.Parse(File.ReadAllText(FindContractFile())));

    private static JsonElement Root => Document.Value.RootElement;

    private static JsonElement Schema(string name) => Root.GetProperty("components").GetProperty("schemas").GetProperty(name);

    private static JsonElement Operation(string path, string method) => Root.GetProperty("paths").GetProperty(path).GetProperty(method);

    [Theory]
    [InlineData("/api/v1/projects/{projectId}/forecasts/{forecastId}/link", "put", "linkForecast")]
    [InlineData("/api/v1/projects/{projectId}/forecasts/{forecastId}/link", "delete", "unlinkForecast")]
    [InlineData("/api/v1/me/tracker-links/{projectId}/candidates", "get", "searchTrackerPersons")]
    [InlineData("/api/v1/me/tracker-links/{projectId}", "get", "getTrackerLink")]
    [InlineData("/api/v1/me/tracker-links/{projectId}", "put", "putTrackerLink")]
    [InlineData("/api/v1/me/tracker-links/{projectId}", "delete", "deleteTrackerLink")]
    [InlineData("/api/v1/projects/{projectId}/tracker-links", "get", "listProjectTrackerLinks")]
    [InlineData("/api/v1/projects/{projectId}/tracker-links/{userId}", "delete", "revokeTrackerLink")]
    [InlineData("/api/v1/me/accuracy", "get", "getMyAccuracy")]
    [InlineData("/api/v1/projects/{projectId}/trust", "get", "getTrust")]
    [InlineData("/api/v1/projects/{projectId}/analytics/estimation", "get", "getEstimationAnalytics")]
    public void Contract_HasTheOperationsOfPlan10WithStableIds(string path, string method, string operationId)
        => Operation(path, method).GetProperty("operationId").GetString().ShouldBe(operationId);

    [Fact]
    public void Contract_ForecastDto_HasTheLinkedIssueAndTheActualTime()
    {
        var forecast = Schema("ForecastDto").GetProperty("properties");

        forecast.TryGetProperty("linkedIssue", out _).ShouldBeTrue();
        forecast.TryGetProperty("actual", out _).ShouldBeTrue();

        Schema("LinkedIssueDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ShouldBe(["issueId", "key", "title", "url"]);
        Schema("ForecastActualDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()
            .ShouldBe(["actualToP50", "actualToUserEstimate", "effortMinutes", "filledAt", "withinRange"]);
    }

    [Fact]
    public void Contract_ForecastListItem_HasTheActualMinutesAndWhetherTheRangeHeld()
    {
        var item = Schema("ForecastListItemDto").GetProperty("properties");

        item.TryGetProperty("actualEffortMinutes", out _).ShouldBeTrue();
        item.TryGetProperty("withinRange", out _).ShouldBeTrue();
    }

    [Fact]
    public void Contract_TrackerLink_CarriesNothingButWhetherItIsLinked()
        => Schema("TrackerLinkDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).ShouldBe(["linked"]);

    [Fact]
    public void Contract_AccuracyProfile_HasTheThresholdsAndBothParts()
    {
        Schema("AccuracyProfileDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()
            .ShouldBe(["estimates", "factor", "forecasts", "minSamples", "points", "projectId"]);
        Schema("AccuracyPointDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()
            .ShouldBe(["actualEffortMinutes", "p15Minutes", "p50Minutes", "p85Minutes"]);
        Schema("AccuracyEstimatesDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()
            .ShouldBe(["issueCount", "medianActualToEstimate", "overrunShare", "status", "withinFactorShare"]);
        Schema("AccuracyForecastsDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()
            .ShouldBe(["count", "medianActualToP50", "nominalCoverage", "status", "unavailableCount", "withinRangeShare"]);
    }

    [Fact]
    public void Contract_Pages_HaveNoPropertyThatNamesAPerson()
    {
        string[] forbidden = ["userId", "personId", "primaryPersonId", "externalAccountId", "accountId", "email", "createdBy"];

        foreach (var schema in new[]
                 {
                     "TrustDto", "TrustGroupDto", "TrustMonthDto", "EstimationAnalyticsDto", "EstimationGroupDto", "AccuracyProfileDto", "AccuracyPointDto",
                     "CalibrationDto", "CalibrationBucketDto", "TypeAnalyticsDto", "TypeAccuracyDto", "DataCoverageDto", "TypeCoverageDto", "TimeSpreadDto",
                     "RefusalsDto", "RefusalReasonDto", "SystemVsHumanDto", "ProjectOverviewDto", "OverviewDataDto", "OverviewForecastsDto",
                     "OverviewSprintPlansDto", "OverviewSprintPlanDto", "OverviewCoverageDto", "OverviewTypeDto",
                 })
        {
            Schema(schema).GetProperty("properties").EnumerateObject().Select(p => p.Name).Intersect(forbidden).ShouldBeEmpty(schema);
        }
    }

    [Fact]
    public void Contract_RequestsOfPlan10_AreDocumented()
    {
        Operation("/api/v1/projects/{projectId}/forecasts/{forecastId}/link", "put").GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString().ShouldEndWith("LinkForecastRequest");
        Operation("/api/v1/me/tracker-links/{projectId}", "put").GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString().ShouldEndWith("PutTrackerLinkRequest");
    }

    private static string FindContractFile()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "openapi", "planner.v1.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("openapi/planner.v1.json was not found above " + AppContext.BaseDirectory);
    }
}
