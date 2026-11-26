using System.Text.Json;

namespace Planner.WebApi.IntegrationTests;

/// <summary>The build generates openapi/planner.v1.json; it is the contract for the frontend.</summary>
public class OpenApiDocumentTests
{
    private static readonly Lazy<JsonDocument> Document = new(() => JsonDocument.Parse(File.ReadAllText(FindContractFile())));

    [Fact]
    public void Contract_ExistsAndIsValidJsonWithOpenApiVersion()
    {
        Document.Value.RootElement.GetProperty("openapi").GetString().ShouldStartWith("3.");
    }

    [Fact]
    public void Contract_ContainsPingWithStableOperationId()
    {
        var get = Document.Value.RootElement.GetProperty("paths").GetProperty("/api/v1/system/ping").GetProperty("get");

        get.GetProperty("operationId").GetString().ShouldBe("getSystemPing");
    }

    [Fact]
    public void Contract_DescribesProblemDetailsWithCodeTraceIdAndErrors()
    {
        var properties = Document.Value.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("ProblemDetails").GetProperty("properties");

        properties.TryGetProperty("code", out _).ShouldBeTrue();
        properties.TryGetProperty("traceId", out _).ShouldBeTrue();
        properties.TryGetProperty("errors", out _).ShouldBeTrue();
    }

    [Fact]
    public void Contract_DeclaresBearerSecurityScheme()
    {
        var bearer = Document.Value.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("bearer");

        bearer.GetProperty("type").GetString().ShouldBe("http");
        bearer.GetProperty("scheme").GetString().ShouldBe("bearer");
        bearer.GetProperty("bearerFormat").GetString().ShouldBe("JWT");
    }

    [Theory]
    [InlineData("/api/v1/auth/register", "post", "register")]
    [InlineData("/api/v1/auth/login", "post", "login")]
    [InlineData("/api/v1/auth/refresh", "post", "refreshSession")]
    [InlineData("/api/v1/auth/logout", "post", "logout")]
    [InlineData("/api/v1/me", "get", "getMe")]
    [InlineData("/api/v1/meta", "get", "getMeta")]
    public void Contract_ContainsTheIdentityOperationsWithStableIds(string path, string method, string operationId)
    {
        var operation = Document.Value.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);

        operation.GetProperty("operationId").GetString().ShouldBe(operationId);
    }

    [Theory]
    [InlineData("/api/v1/me", "get", true)]
    [InlineData("/api/v1/meta", "get", false)]
    [InlineData("/api/v1/auth/login", "post", false)]
    [InlineData("/api/v1/auth/refresh", "post", false)]
    [InlineData("/api/v1/system/ping", "get", false)]
    public void Contract_MarksOnlyProtectedOperationsWithTheBearerScheme(string path, string method, bool protectedOperation)
    {
        var operation = Document.Value.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);

        var hasBearer = operation.TryGetProperty("security", out var security)
                        && security.EnumerateArray().Any(requirement => requirement.TryGetProperty("bearer", out _));
        hasBearer.ShouldBe(protectedOperation);
    }

    [Theory]
    [InlineData("/api/v1/auth/login", "post", "200", true)]
    [InlineData("/api/v1/me", "get", "200", false)]
    [InlineData("/api/v1/meta", "get", "200", false)]
    public void Contract_HasExamplesForLoginMeAndMeta(string path, string method, string status, bool hasRequestExample)
    {
        var operation = Document.Value.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);

        operation.GetProperty("responses").GetProperty(status).GetProperty("content").GetProperty("application/json")
            .TryGetProperty("example", out _).ShouldBeTrue("response example");
        if (hasRequestExample)
        {
            operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
                .TryGetProperty("example", out _).ShouldBeTrue("request example");
        }
    }

    [Theory]
    [InlineData("/api/v1/projects/{projectId}/members", "get", "listMembers")]
    [InlineData("/api/v1/projects/{projectId}/members", "post", "addMember")]
    [InlineData("/api/v1/projects/{projectId}/members/{userId}", "put", "changeMemberRole")]
    [InlineData("/api/v1/projects/{projectId}/members/{userId}", "delete", "removeMember")]
    [InlineData("/api/v1/projects/{id}/forecast-parameters", "get", "getForecastParameters")]
    [InlineData("/api/v1/projects/{id}/forecast-parameters", "patch", "updateForecastParameters")]
    [InlineData("/api/v1/projects/{id}", "delete", "deleteProject")]
    [InlineData("/api/v1/projects/{projectId}/audit", "get", "listAuditEntries")]
    public void Contract_ContainsTheAdministrationOperationsOfAProject(string path, string method, string operationId)
    {
        var operation = Document.Value.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);

        operation.GetProperty("operationId").GetString().ShouldBe(operationId);
        operation.GetProperty("security").EnumerateArray().Any(requirement => requirement.TryGetProperty("bearer", out _)).ShouldBeTrue("needs a signed-in user");
    }

    [Theory]
    [InlineData("/api/v1/projects/{projectId}/members", "post", "201", true)]
    [InlineData("/api/v1/projects/{id}/forecast-parameters", "get", "200", false)]
    [InlineData("/api/v1/projects/{id}/forecast-parameters", "patch", "200", true)]
    [InlineData("/api/v1/projects/{projectId}/audit", "get", "200", false)]
    public void Contract_HasExamplesForTheMainAdministrationOperations(string path, string method, string status, bool hasRequestExample)
    {
        var operation = Document.Value.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);

        operation.GetProperty("responses").GetProperty(status).GetProperty("content").GetProperty("application/json")
            .TryGetProperty("example", out _).ShouldBeTrue("response example");
        if (hasRequestExample)
        {
            operation.GetProperty("requestBody").GetProperty("content").GetProperty("application/json")
                .TryGetProperty("example", out _).ShouldBeTrue("request example");
        }
    }

    [Fact]
    public void Contract_DeletingAProjectAnswersWithNoContent_AndTheMemberListCarriesAddresses()
    {
        var schemas = Document.Value.RootElement.GetProperty("components").GetProperty("schemas");
        var delete = Document.Value.RootElement.GetProperty("paths").GetProperty("/api/v1/projects/{id}").GetProperty("delete");

        delete.GetProperty("responses").TryGetProperty("204", out _).ShouldBeTrue();
        schemas.GetProperty("MemberDto").GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["userId", "displayName", "email", "role", "addedAt"], ignoreOrder: true);
        schemas.GetProperty("ForecastParametersUpdateDto").GetProperty("properties").TryGetProperty("alphaText", out _).ShouldBeTrue();
        schemas.GetProperty("ForecastParametersSettingsDto").GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["engine", "parameters", "defaults", "bounds", "textMode", "defaultTextMode", "availableTextModes", "textIndex"]);
        schemas.GetProperty("ParameterBoundsDto").GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["min", "max", "minExclusive", "maxExclusive", "mustBeLessThan"]);
        schemas.TryGetProperty("ComplexityMappingUpdateDto", out _).ShouldBeFalse("plan 14: the complexity mapping cannot be changed any more");
    }

    [Fact]
    public void Contract_ForecastInputOptions_HasTheTypesComponentsAndLabels()
    {
        var root = Document.Value.RootElement;
        var operation = root.GetProperty("paths").GetProperty("/api/v1/projects/{projectId}/forecast-input-options").GetProperty("get");
        operation.GetProperty("operationId").GetString().ShouldBe("getForecastInputOptions");
        operation.GetProperty("responses").TryGetProperty("200", out _).ShouldBeTrue();
        operation.GetProperty("responses").TryGetProperty("404", out _).ShouldBeTrue();
        operation.GetProperty("responses").TryGetProperty("403", out _).ShouldBeFalse("any member may call it");

        var schemas = root.GetProperty("components").GetProperty("schemas");
        schemas.GetProperty("ForecastInputOptionsDto").GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["types", "components", "labels"], ignoreOrder: true);
        schemas.GetProperty("ForecastInputTypeDto").GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["name", "eligibleCount", "forecastable"], ignoreOrder: true);
        schemas.GetProperty("ForecastInputValueDto").GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["name", "count"], ignoreOrder: true);
    }

    [Fact]
    public void Contract_MeExample_UsesCamelCaseRoles()
    {
        var example = Document.Value.RootElement.GetProperty("paths").GetProperty("/api/v1/me").GetProperty("get")
            .GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("example");

        example.GetProperty("memberships").EnumerateArray().Select(m => m.GetProperty("role").GetString()).ShouldBe(["teamLead", "developer"]);
    }

    [Fact]
    public void Contract_EnumsAreStringsInCamelCase()
    {
        var schemas = Document.Value.RootElement.GetProperty("components").GetProperty("schemas");

        var role = schemas.GetProperty("ProjectRole");
        role.GetProperty("type").GetString().ShouldBe("string");
        role.GetProperty("enum").EnumerateArray().Select(v => v.GetString()).ShouldBe(["developer", "teamLead"]);
        schemas.GetProperty("TrackerType").GetProperty("enum").EnumerateArray().Select(v => v.GetString()).ShouldBe(["jira", "azureDevOps", "fake"]);
    }

    [Fact]
    public void Contract_NumbersAreNumbersNotStrings()
    {
        var alpha = Document.Value.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("ForecastParameters").GetProperty("properties").GetProperty("alphaText");

        alpha.GetProperty("type").ToString().ShouldBe("number");
        alpha.TryGetProperty("pattern", out _).ShouldBeFalse();
    }

    [Fact]
    public void Contract_AuthResponseCarriesNoRefreshToken()
    {
        var properties = Document.Value.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("AuthResponse").GetProperty("properties");

        properties.EnumerateObject().Select(p => p.Name).ShouldBe(["accessToken", "tokenType", "expiresAt", "user"]);
    }

    [Fact]
    public void Contract_RequestsAndResponsesAreJsonOnly()
    {
        var login = Document.Value.RootElement.GetProperty("paths").GetProperty("/api/v1/auth/login").GetProperty("post");

        login.GetProperty("requestBody").GetProperty("content").EnumerateObject().Select(c => c.Name).ShouldBe(["application/json"]);
    }

    [Fact]
    public void Contract_DescribesDateTimeAsString()
    {
        var time = Document.Value.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty("PingResponse").GetProperty("properties").GetProperty("time");

        time.GetProperty("type").GetString().ShouldBe("string");
        time.GetProperty("format").GetString().ShouldBe("date-time");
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
