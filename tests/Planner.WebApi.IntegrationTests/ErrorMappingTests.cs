using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Planner.Application.Common;
using Planner.WebApi.IntegrationTests.TestSupport;
using Planner.WebApi.Mapping;

namespace Planner.WebApi.IntegrationTests;

public class ErrorMappingTests : IClassFixture<PlannerApiFactory>
{
    public ErrorMappingTests(PlannerApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    private readonly HttpClient _client;

    [Fact]
    public async Task NotFound_ReturnsProblemDetails404WithCodeAndTraceId()
    {
        var response = await _client.GetAsync("/api/v1/test-errors/fail/notFound", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");

        using var json = await ReadAsync(response);
        json.RootElement.GetProperty("code").GetString().ShouldBe("x.y");
        json.RootElement.GetProperty("status").GetInt32().ShouldBe(404);
        json.RootElement.GetProperty("title").GetString().ShouldBe("Not Found");
        json.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        json.RootElement.TryGetProperty("errors", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("validation", HttpStatusCode.BadRequest)]
    [InlineData("unauthorized", HttpStatusCode.Unauthorized)]
    [InlineData("forbidden", HttpStatusCode.Forbidden)]
    [InlineData("notFound", HttpStatusCode.NotFound)]
    [InlineData("conflict", HttpStatusCode.Conflict)]
    [InlineData("externalService", HttpStatusCode.BadGateway)]
    [InlineData("unexpected", HttpStatusCode.InternalServerError)]
    public async Task ErrorType_IsMappedToHttpStatus(string type, HttpStatusCode expected)
    {
        var response = await _client.GetAsync($"/api/v1/test-errors/fail/{type}", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(expected);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Validation_ReturnsFieldCodesInErrors()
    {
        var response = await _client.GetAsync("/api/v1/test-errors/fail/validation", TestContext.Current.CancellationToken);

        using var json = await ReadAsync(response);
        json.RootElement.GetProperty("code").GetString().ShouldBe("validation.failed");
        var codes = json.RootElement.GetProperty("errors").GetProperty("name").EnumerateArray().Select(e => e.GetString());
        codes.ShouldBe(["required", "too_long"]);
    }

    [Fact]
    public async Task SuccessWithValue_Returns200()
    {
        var response = await _client.GetAsync("/api/v1/test-errors/ok", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<int>(TestContext.Current.CancellationToken)).ShouldBe(42);
    }

    [Fact]
    public async Task SuccessWithoutValue_Returns204()
    {
        var response = await _client.GetAsync("/api/v1/test-errors/no-content", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task UnhandledException_Returns500WithoutDetails()
    {
        var response = await _client.GetAsync("/api/v1/test-errors/throw", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        response.Headers.Contains("X-Correlation-Id").ShouldBeTrue("correlation id survives the exception handler");

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldNotContain("sensitive internal detail");
        body.ShouldNotContain("InvalidOperationException");
        body.ShouldNotContain("StackTrace", Case.Insensitive);

        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("code").GetString().ShouldBe("unexpected");
        json.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task MalformedJsonBody_ReturnsValidationProblemWithCodes()
    {
        using var content = new StringContent("""{ "name": "x", "count": "not-a-number" }""", Encoding.UTF8, "application/json");

        var response = await _client.PostAsync("/api/v1/test-errors/body", content, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var json = await ReadAsync(response);
        json.RootElement.GetProperty("code").GetString().ShouldBe("validation.failed");
        json.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
        json.RootElement.GetProperty("errors").GetProperty("count").EnumerateArray().Select(e => e.GetString())
            .ShouldBe(["invalid_format"]);
    }

    [Fact]
    public async Task ValidBody_RoundTripsWithCamelCase()
    {
        var response = await _client.PostAsJsonAsync("/api/v1/test-errors/body", new TestBody("n", 3), TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldBe("""{"name":"n","count":3}""");
    }

    [Theory]
    [InlineData(ErrorType.Validation, 400)]
    [InlineData(ErrorType.Unauthorized, 401)]
    [InlineData(ErrorType.Forbidden, 403)]
    [InlineData(ErrorType.NotFound, 404)]
    [InlineData(ErrorType.Conflict, 409)]
    [InlineData(ErrorType.ExternalService, 502)]
    [InlineData(ErrorType.Unexpected, 500)]
    public void ToStatusCode_MapsEveryErrorType(ErrorType type, int expected)
        => ProblemDetailsMapper.ToStatusCode(type).ShouldBe(expected);

    [Fact]
    public void ToStatusCode_EveryErrorTypeIsMappedExplicitly()
    {
        // 500 is the fallback, so only Unexpected may use it: a new ErrorType must get its own status.
        Enum.GetValues<ErrorType>()
            .Where(type => type != ErrorType.Unexpected)
            .ShouldAllBe(type => ProblemDetailsMapper.ToStatusCode(type) != 500);
    }

    [Fact]
    public async Task ExternalService_ProblemCarriesTheCodeAndIsNeverAnAuthenticationStatus()
    {
        var response = await _client.GetAsync("/api/v1/test-errors/fail/externalService", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        ((int)response.StatusCode).ShouldNotBeOneOf(401, 403);
        using var json = await ReadAsync(response);
        json.RootElement.GetProperty("code").GetString().ShouldBe("x.y");
        json.RootElement.GetProperty("status").GetInt32().ShouldBe(502);
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
}
