using System.Text.Json;

namespace Planner.WebApi.IntegrationTests.Forecasting;

/// <summary>The forecast operations in <c>openapi/planner.v1.json</c>, the contract for the frontend.</summary>
public class ForecastContractTests
{
    private static readonly Lazy<JsonDocument> Document = new(() => JsonDocument.Parse(File.ReadAllText(FindContractFile())));

    private static JsonElement Root => Document.Value.RootElement;

    private static JsonElement Operation(string path, string method) => Root.GetProperty("paths").GetProperty(path).GetProperty(method);

    [Theory]
    [InlineData("/api/v1/projects/{projectId}/forecasts", "post", "createForecast")]
    [InlineData("/api/v1/projects/{projectId}/forecasts", "get", "listForecasts")]
    [InlineData("/api/v1/projects/{projectId}/forecasts/{forecastId}", "get", "getForecast")]
    [InlineData("/api/v1/projects/{projectId}/forecasts/{forecastId}/recalculate", "post", "recalculateForecast")]
    [InlineData("/api/v1/projects/{projectId}/issues/search", "get", "searchIssues")]
    [InlineData("/api/v1/projects/{projectId}/issues/{issueId}", "get", "getIssue")]
    public void Contract_HasTheForecastOperationsWithStableIds(string path, string method, string operationId)
        => Operation(path, method).GetProperty("operationId").GetString().ShouldBe(operationId);

    [Fact]
    public void Contract_CreateForecast_HasExamplesForTheRequestAndBothKindsOfAnswer()
    {
        var operation = Operation("/api/v1/projects/{projectId}/forecasts", "post");

        operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").TryGetProperty("example", out _).ShouldBeTrue("request example");

        var answers = operation.GetProperty("responses").GetProperty("201").GetProperty("content").GetProperty("application/json").GetProperty("examples");
        answers.GetProperty("ok").GetProperty("value").GetProperty("status").GetString().ShouldBe("ok");
        var abstained = answers.GetProperty("abstained").GetProperty("value");
        abstained.GetProperty("status").GetString().ShouldBe("abstained");
        abstained.GetProperty("abstain").GetProperty("reason").GetString().ShouldBe("tooFewIssues");
    }

    [Fact]
    public void Contract_RecalculateForecast_HasExamplesAndDescribesTheStoredActions()
    {
        var operation = Operation("/api/v1/projects/{projectId}/forecasts/{forecastId}/recalculate", "post");

        operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").TryGetProperty("example", out _).ShouldBeTrue();
        var example = operation.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("example");
        example.GetProperty("previous").GetProperty("revision").GetInt32().ShouldBe(1);
        example.GetProperty("userActions").GetProperty("excluded").GetArrayLength().ShouldBe(1);

        var description = operation.GetProperty("description").GetString()!;
        description.ShouldContain("stored with the forecast, also when the result is a refusal");
        description.ShouldContain("left out of the body keeps the stored value");
        description.ShouldContain("userActions");
        description.ShouldNotContain("empty body cancels");
    }

    [Fact]
    public void Contract_TheMembersOfARecalculation_AreAllOptional_AndAForecastAlwaysHasTheActions()
    {
        var schemas = Root.GetProperty("components").GetProperty("schemas");

        var request = schemas.GetProperty("RecalculateForecastRequest");
        request.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ShouldBe(["excluded", "forced", "userEstimateMinutes"]);
        request.TryGetProperty("required", out _).ShouldBeFalse("a member that is left out keeps the stored value");

        var forecast = schemas.GetProperty("ForecastDto");
        forecast.GetProperty("required").EnumerateArray().Select(name => name.GetString()).ShouldContain("userActions");
        schemas.GetProperty("UserActionsDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ShouldBe(["excluded", "forced"]);
        schemas.GetProperty("UserExclusionDto").GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ShouldBe(["issueId", "note", "reason"]);
    }

    [Fact]
    public void Contract_ForecastDto_HasTheFieldsOfTheStableContract()
    {
        var forecast = Root.GetProperty("components").GetProperty("schemas").GetProperty("ForecastDto").GetProperty("properties");

        foreach (var name in new[]
                 {
                     "id", "projectId", "revision", "createdAt", "updatedAt", "input", "status", "p15Minutes", "p50Minutes", "p85Minutes",
                     "source", "confidence", "risk", "analogCount", "cluster", "textMode", "model", "asOf",
                     "nominalCoverage", "analogs", "abstain", "previous", "linkedExternalKey",
                 })
        {
            forecast.TryGetProperty(name, out _).ShouldBeTrue($"ForecastDto.{name}");
        }

        // The method of the earlier engine is gone from the contract.
        foreach (var name in new[] { "z", "effectiveAnalogCount", "calibration", "breakdown" })
        {
            forecast.TryGetProperty(name, out _).ShouldBeFalse($"ForecastDto.{name}");
        }

        var analog = Root.GetProperty("components").GetProperty("schemas").GetProperty("AnalogDto").GetProperty("properties");
        foreach (var name in new[] { "similarity", "whySimilar", "targetMinutes", "targetSource", "originalEstimateMinutes", "completedAt", "excluded", "addedManually" })
        {
            analog.TryGetProperty(name, out _).ShouldBeTrue($"AnalogDto.{name}");
        }

        foreach (var name in new[] { "distance", "weight", "hint", "contribution" })
        {
            analog.TryGetProperty(name, out _).ShouldBeFalse($"AnalogDto.{name}");
        }
    }

    [Fact]
    public void Contract_AnalogsHaveNoPersonAtAll()
    {
        var schemas = Root.GetProperty("components").GetProperty("schemas");

        foreach (var schema in new[] { "AnalogDto", "NearestIssueDto", "IssueDetailsDto", "IssueSearchItemDto" })
        {
            var names = schemas.GetProperty(schema).GetProperty("properties").EnumerateObject().Select(p => p.Name.ToLowerInvariant());
            names.ShouldNotContain(name => name.Contains("assignee", StringComparison.Ordinal)
                                           || name.Contains("person", StringComparison.Ordinal)
                                           || name.Contains("account", StringComparison.Ordinal)
                                           || name.Contains("email", StringComparison.Ordinal), schema);
        }
    }

    private static string FindContractFile()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "planner-api.sln")))
        {
            directory = directory.Parent;
        }

        var path = Path.Combine(directory?.FullName ?? throw new InvalidOperationException("planner-api.sln not found"), "openapi", "planner.v1.json");
        File.Exists(path).ShouldBeTrue($"{path} must be produced by building Planner.WebApi");
        return path;
    }
}
