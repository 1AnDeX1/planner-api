using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Planner.Domain.Projects;
using Planner.Infrastructure.Persistence;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests;

/// <summary>Connections and projects end to end with the real pipeline, the demo tracker and a real database.</summary>
[Trait("UC", "UC-01")]
public class ConnectionsAndProjectsFlowTests : IClassFixture<DatabaseApiFactory>
{
    private const string Token = "tok-SECRET-9f3a7c1e-do-not-log";
    private const string DemoUrl = "https://demo.fake.local";

    private readonly DatabaseApiFactory _factory;

    public ConnectionsAndProjectsFlowTests(DatabaseApiFactory factory)
    {
        _factory = factory;
        Client = factory.CreateClient();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly int[] ShortWeek = [1, 2, 3, 4];

    private static readonly object[] SplitDay = [new { from = "08:00", to = "12:00" }, new { from = "13:00", to = "17:00" }];

    private static readonly string[] MayDay = ["2026-05-01"];

    private HttpClient Client { get; }

    // ---- helpers

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Web);
        }

        return await Client.SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> PostAsync(string url, string token, object? body = null) => SendAsync(HttpMethod.Post, url, token, body);

    private Task<HttpResponseMessage> PutAsync(string url, string token, object? body) => SendAsync(HttpMethod.Put, url, token, body);

    private Task<HttpResponseMessage> DeleteAsync(string url, string token) => SendAsync(HttpMethod.Delete, url, token);

    private Task<HttpResponseMessage> GetAsync(string url, string token) => Client.GetAsync(url, token);

    private async Task<Guid> CreateConnectionAsync(string token, string baseUrl = DemoUrl, bool withToken = false)
    {
        object body = withToken
            ? new { trackerType = "fake", displayName = "Demo tracker", baseUrl, authMode = "apiToken", credentials = new { email = "ann@example.com", token = Token } }
            : new { trackerType = "fake", displayName = "Demo tracker", baseUrl, authMode = "none" };

        var response = await PostAsync("/api/v1/connections", token, body);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        using var json = await response.ReadJsonAsync();
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private async Task<JsonDocument> CreateProjectAsync(string token, Guid connectionId, string externalProjectId = "10001")
    {
        var response = await PostAsync("/api/v1/projects", token, new { connectionId, externalProjectId });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await response.ReadJsonAsync();
    }

    private async Task<(Registered User, Guid ProjectId, Guid ConnectionId)> SetUpProjectAsync()
    {
        var user = await Client.RegisterAsync();
        var connectionId = await CreateConnectionAsync(user.AccessToken);
        using var project = await CreateProjectAsync(user.AccessToken, connectionId);
        return (user, project.RootElement.GetProperty("id").GetGuid(), connectionId);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync(Ct));
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("code").GetString().ShouldBe(code);
        json.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field, params string[] codes)
    {
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "validation.failed");
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()).ShouldBe(codes, ignoreOrder: true);
    }

    private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    // ---- 1. the golden path

    [DockerFact]
    public async Task GoldenPath_RegisterConnectProjectsLinkAndSeeTeamLeadMembership()
    {
        var user = await Client.RegisterAsync();

        // connect the demo tracker
        var connectionId = await CreateConnectionAsync(user.AccessToken);

        // the tracker's projects, none linked yet
        var projects = await GetAsync($"/api/v1/connections/{connectionId}/projects", user.AccessToken);
        projects.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var listed = await projects.ReadJsonAsync())
        {
            listed.RootElement.EnumerateArray()
                .Select(p => (p.GetProperty("key").GetString(), p.GetProperty("alreadyLinked").GetBoolean()))
                .ShouldBe([("DEMO", false), ("SMALL", false)]);
        }

        // link DEMO
        using var project = await CreateProjectAsync(user.AccessToken, connectionId);
        var root = project.RootElement;
        root.GetProperty("name").GetString().ShouldBe("Demo Shop");
        root.GetProperty("externalKey").GetString().ShouldBe("DEMO");
        root.GetProperty("trackerType").GetString().ShouldBe("fake");
        root.GetProperty("connectionId").GetGuid().ShouldBe(connectionId);
        root.GetProperty("workDayMinutes").GetInt32().ShouldBe(480);
        root.TryGetProperty("mappingVersion", out _).ShouldBeFalse("there is no mapping of statuses any more");
        root.TryGetProperty("workCalendar", out _).ShouldBeFalse("there is no working calendar any more");
        root.GetProperty("readiness").GetProperty("level").GetString().ShouldBe("red");
        root.GetProperty("readiness").GetProperty("eligibleCount").GetInt32().ShouldBe(0);
        root.GetProperty("readiness").GetProperty("nMin").GetInt32().ShouldBe(5);
        root.GetProperty("forecastParameters").GetProperty("alphaText").GetDouble().ShouldBe(0.6);
        root.TryGetProperty("complexityMapping", out _).ShouldBeFalse("plan 14 removed it from the project");
        root.GetProperty("capabilities").GetProperty("supportsSprints").GetBoolean().ShouldBeTrue();
        root.GetProperty("capabilities").GetProperty("supportsBacklog").GetBoolean().ShouldBeTrue();
        root.GetProperty("capabilities").GetProperty("supportsLinks").GetBoolean().ShouldBeFalse();
        var projectId = root.GetProperty("id").GetGuid();

        // /me shows the membership as team lead
        using (var me = await (await GetAsync("/api/v1/me", user.AccessToken)).ReadJsonAsync())
        {
            var membership = me.RootElement.GetProperty("memberships").EnumerateArray().Single();
            membership.GetProperty("projectId").GetGuid().ShouldBe(projectId);
            membership.GetProperty("projectName").GetString().ShouldBe("Demo Shop");
            membership.GetProperty("role").GetString().ShouldBe("teamLead");
        }

        // the project is now marked as linked, and shows in the lists
        using (var listed = await (await GetAsync($"/api/v1/connections/{connectionId}/projects?q=demo", user.AccessToken)).ReadJsonAsync())
        {
            var only = listed.RootElement.EnumerateArray().Single();
            only.GetProperty("key").GetString().ShouldBe("DEMO");
            only.GetProperty("alreadyLinked").GetBoolean().ShouldBeTrue();
        }

        using (var page = await (await GetAsync("/api/v1/projects?page=1&pageSize=20", user.AccessToken)).ReadJsonAsync())
        {
            page.RootElement.GetProperty("totalCount").GetInt32().ShouldBe(1);
            page.RootElement.GetProperty("page").GetInt32().ShouldBe(1);
            page.RootElement.GetProperty("pageSize").GetInt32().ShouldBe(20);
            page.RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(projectId);
        }

        using var details = await (await GetAsync($"/api/v1/projects/{projectId}", user.AccessToken)).ReadJsonAsync();
        details.RootElement.GetProperty("id").GetGuid().ShouldBe(projectId);

        // the connection list shows it without secrets
        using var connections = await (await GetAsync("/api/v1/connections", user.AccessToken)).ReadJsonAsync();
        var connection = connections.RootElement.EnumerateArray().Single();
        connection.GetProperty("trackerType").GetString().ShouldBe("fake");
        connection.GetProperty("authMode").GetString().ShouldBe("none");
        connection.GetProperty("status").GetString().ShouldBe("active");
        connection.GetProperty("lastCheckedAt").GetString().ShouldEndWith("Z");
    }

    // ---- 2. no secrets in any response or log

    [DockerFact]
    public async Task Secrets_NeverAppearInResponsesOrLogs()
    {
        var mark = _factory.Logs.Mark();
        var user = await Client.RegisterAsync();
        var raw = new List<string>();

        async Task<HttpResponseMessage> Track(Task<HttpResponseMessage> call)
        {
            var response = await call;
            raw.Add(await response.Content.ReadAsStringAsync(Ct));
            return response;
        }

        var create = await Track(PostAsync("/api/v1/connections", user.AccessToken, new
        {
            trackerType = "fake",
            displayName = "Demo tracker",
            baseUrl = DemoUrl,
            authMode = "apiToken",
            credentials = new { email = "ann@example.com", token = Token },
        }));
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        var connectionId = Guid.Parse(JsonDocument.Parse(raw[^1]).RootElement.GetProperty("id").GetString()!);

        await Track(GetAsync("/api/v1/connections", user.AccessToken));
        await Track(PostAsync($"/api/v1/connections/{connectionId}/test", user.AccessToken));
        (await Track(PutAsync($"/api/v1/connections/{connectionId}/credentials", user.AccessToken, new { credentials = new { email = "ann@example.com", token = Token + "-v2" } })))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        await Track(GetAsync($"/api/v1/connections/{connectionId}/projects", user.AccessToken));

        // failing calls with the secret in the body: validation error, tracker rejection and tracker outage
        await Track(PostAsync("/api/v1/connections", user.AccessToken, new
        {
            trackerType = "fake",
            displayName = "Rejected",
            baseUrl = "https://rejected.fake.local",
            authMode = "apiToken",
            credentials = new { email = "ann@example.com", token = Token },
        }));
        await Track(PostAsync("/api/v1/connections", user.AccessToken, new
        {
            trackerType = "fake",
            displayName = "Down",
            baseUrl = "https://down.fake.local",
            authMode = "apiToken",
            credentials = new { email = "ann@example.com", token = Token },
        }));
        await Track(PostAsync("/api/v1/connections", user.AccessToken, new
        {
            trackerType = "fake",
            displayName = new string('x', 500),
            baseUrl = DemoUrl,
            authMode = "apiToken",
            credentials = new { email = "ann@example.com", token = Token },
        }));

        raw.ShouldNotBeEmpty();
        raw.ShouldAllBe(body => !body.Contains("tok-SECRET", StringComparison.Ordinal));
        raw.ShouldAllBe(body => !body.Contains("ann@example.com", StringComparison.Ordinal));
        raw.ShouldAllBe(body => !body.Contains("credentials", StringComparison.OrdinalIgnoreCase) || body.Contains("hasCredentials", StringComparison.Ordinal) || body.Contains("tracker.", StringComparison.Ordinal));
        raw.ShouldAllBe(body => !body.Contains("encrypted", StringComparison.OrdinalIgnoreCase));

        _factory.Logs.EventsSince(mark).ShouldNotContainSecrets(("tracker token", Token), ("tracker token v2", Token + "-v2"), ("tracker account email", "ann@example.com"));

        // the stored payload is protected, not the plain JSON
        var stored = await WithDbAsync(db => db.TrackerConnections.AsNoTracking().Where(c => c.Id == connectionId).Select(c => c.EncryptedCredentials).SingleAsync(Ct));
        stored.ShouldNotContain("tok-SECRET");
        stored.ShouldNotContain("ann@example.com");
    }

    // ---- 3. isolation between users

    [DockerFact]
    public async Task AnotherUser_CannotSeeOrTouchForeignConnectionsAndProjects()
    {
        var (owner, projectId, connectionId) = await SetUpProjectAsync();
        var stranger = await Client.RegisterAsync();
        var token = stranger.AccessToken;

        var strangerConnections = await (await GetAsync("/api/v1/connections", token)).ReadJsonAsync();
        strangerConnections.RootElement.GetArrayLength().ShouldBe(0);
        using (var strangerProjects = await (await GetAsync("/api/v1/projects", token)).ReadJsonAsync())
        {
            strangerProjects.RootElement.GetProperty("totalCount").GetInt32().ShouldBe(0);
        }

        await AssertProblemAsync(await PostAsync($"/api/v1/connections/{connectionId}/test", token), HttpStatusCode.NotFound, "connection.not_found");
        await AssertProblemAsync(await DeleteAsync($"/api/v1/connections/{connectionId}", token), HttpStatusCode.NotFound, "connection.not_found");
        await AssertProblemAsync(await GetAsync($"/api/v1/connections/{connectionId}/projects", token), HttpStatusCode.NotFound, "connection.not_found");
        await AssertProblemAsync(
            await PutAsync($"/api/v1/connections/{connectionId}/credentials", token, new { credentials = new { email = "x@y.zz", token = "t" } }),
            HttpStatusCode.NotFound,
            "connection.not_found");
        await AssertProblemAsync(
            await PostAsync("/api/v1/projects", token, new { connectionId, externalProjectId = "10002" }),
            HttpStatusCode.NotFound,
            "connection.not_found");

        await AssertProblemAsync(await GetAsync($"/api/v1/projects/{projectId}", token), HttpStatusCode.NotFound, "project.not_found");
        await AssertProblemAsync(await GetAsync($"/api/v1/projects/{Guid.NewGuid()}", token), HttpStatusCode.NotFound, "project.not_found");

        // the owner is unaffected
        (await GetAsync($"/api/v1/projects/{projectId}", owner.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [DockerFact]
    public async Task Endpoints_RequireSignIn()
    {
        foreach (var url in new[] { "/api/v1/connections", "/api/v1/projects", $"/api/v1/projects/{Guid.NewGuid()}" })
        {
            var response = await Client.GetAsync(url, Ct);

            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "auth.unauthorized");
        }

        var post = await Client.PostAsJsonAsync("/api/v1/projects", new { connectionId = Guid.NewGuid(), externalProjectId = "1" }, Ct);
        post.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- 4. a developer sees the project but cannot configure it

    [DockerFact]
    public async Task Developer_CanReadTheProjectButNotConfigureIt()
    {
        var (lead, projectId, _) = await SetUpProjectAsync();
        var developer = await Client.RegisterAsync();
        await WithDbAsync(async db =>
        {
            var project = await db.Projects.Include(p => p.Members).SingleAsync(p => p.Id == projectId, Ct);
            project.AddMember(developer.UserId, ProjectRole.Developer, lead.UserId, DateTimeOffset.UtcNow);
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        (await GetAsync($"/api/v1/projects/{projectId}", developer.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var me = await (await GetAsync("/api/v1/me", developer.AccessToken)).ReadJsonAsync())
        {
            me.RootElement.GetProperty("memberships").EnumerateArray().Single().GetProperty("role").GetString().ShouldBe("developer");
        }

        await AssertProblemAsync(await GetAsync($"/api/v1/projects/{projectId}/forecast-parameters", developer.AccessToken), HttpStatusCode.Forbidden, "project.team_lead_required");
        await AssertProblemAsync(await GetAsync($"/api/v1/projects/{projectId}/members", developer.AccessToken), HttpStatusCode.Forbidden, "project.team_lead_required");
    }

    // ---- 6. tracker failures and the URL policy

    [DockerTheory]
    [InlineData("rejected.fake.local", HttpStatusCode.BadRequest, "tracker.credentials_rejected")]
    [InlineData("forbidden.fake.local", HttpStatusCode.BadRequest, "tracker.permission_denied")]
    [InlineData("down.fake.local", HttpStatusCode.BadGateway, "tracker.unavailable")]
    [InlineData("ratelimited.fake.local", HttpStatusCode.BadGateway, "tracker.rate_limited")]
    public async Task TrackerFailures_AreReportedWithTheirCodeAndNeverAsAuthenticationErrors(string host, HttpStatusCode status, string code)
    {
        var user = await Client.RegisterAsync();

        var response = await PostAsync("/api/v1/connections", user.AccessToken, new
        {
            trackerType = "fake",
            displayName = "Scenario",
            baseUrl = $"https://{host}",
            authMode = "none",
        });

        await AssertProblemAsync(response, status, code);
        response.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);
        response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);

        // nothing was stored
        using var connections = await (await GetAsync("/api/v1/connections", user.AccessToken)).ReadJsonAsync();
        connections.RootElement.GetArrayLength().ShouldBe(0);
    }

    [DockerFact]
    public async Task UrlPolicy_And_Availability_AreEnforced()
    {
        var user = await Client.RegisterAsync();

        static object Jira(string baseUrl) => new
        {
            trackerType = "jira",
            displayName = "Acme",
            baseUrl,
            authMode = "apiToken",
            credentials = new { email = "ann@example.com", token = "t" },
        };

        // http for Jira
        await AssertFieldErrorAsync(await PostAsync("/api/v1/connections", user.AccessToken, Jira("http://acme.atlassian.net")), "baseUrl", "must_be_https");
        // a host outside the allowed suffixes
        await AssertFieldErrorAsync(await PostAsync("/api/v1/connections", user.AccessToken, Jira("https://evil.example.com")), "baseUrl", "host_not_allowed");
        // user info
        await AssertFieldErrorAsync(await PostAsync("/api/v1/connections", user.AccessToken, Jira("https://u:p@acme.atlassian.net")), "baseUrl", "invalid_format");
        // Azure DevOps is never available
        await AssertFieldErrorAsync(
            await PostAsync("/api/v1/connections", user.AccessToken, new { trackerType = "azureDevOps", displayName = "A", baseUrl = "https://dev.azure.com/org", authMode = "apiToken", credentials = new { email = "a@b.co", token = "t" } }),
            "trackerType",
            "not_available");
        // an API token connection needs its credentials
        await AssertFieldErrorAsync(
            await PostAsync("/api/v1/connections", user.AccessToken, new { trackerType = "fake", displayName = "F", baseUrl = DemoUrl, authMode = "apiToken" }),
            "credentials",
            "required");
        // a missing type is "required", not silently the first enum member
        await AssertFieldErrorAsync(
            await PostAsync("/api/v1/connections", user.AccessToken, new { displayName = "F", baseUrl = DemoUrl, authMode = "none" }),
            "trackerType",
            "required");

        using var connections = await (await GetAsync("/api/v1/connections", user.AccessToken)).ReadJsonAsync();
        connections.RootElement.GetArrayLength().ShouldBe(0);
    }

    [DockerFact]
    public async Task TestConnection_ReportsTrackerFailuresInTheBodyAndUpdatesTheStatus()
    {
        var user = await Client.RegisterAsync();
        var connectionId = await CreateConnectionAsync(user.AccessToken);

        var ok = await PostAsync($"/api/v1/connections/{connectionId}/test", user.AccessToken);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var body = await ok.ReadJsonAsync())
        {
            body.RootElement.GetProperty("ok").GetBoolean().ShouldBeTrue();
            body.RootElement.GetProperty("status").GetString().ShouldBe("active");
            body.RootElement.GetProperty("checkedAt").GetString().ShouldEndWith("Z");
            body.RootElement.GetProperty("errorCode").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        // the tracker starts rejecting the credentials
        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "UPDATE planner.tracker_connection SET base_url = 'https://rejected.fake.local' WHERE id = {0}", connectionId));
        var rejected = await PostAsync($"/api/v1/connections/{connectionId}/test", user.AccessToken);
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, "a tracker failure is a result, not a failed request");
        using (var body = await rejected.ReadJsonAsync())
        {
            body.RootElement.GetProperty("ok").GetBoolean().ShouldBeFalse();
            body.RootElement.GetProperty("status").GetString().ShouldBe("invalid");
            body.RootElement.GetProperty("errorCode").GetString().ShouldBe("tracker.credentials_rejected");
        }

        // a temporary outage leaves the status as it is
        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "UPDATE planner.tracker_connection SET base_url = 'https://down.fake.local' WHERE id = {0}", connectionId));
        using (var body = await (await PostAsync($"/api/v1/connections/{connectionId}/test", user.AccessToken)).ReadJsonAsync())
        {
            body.RootElement.GetProperty("ok").GetBoolean().ShouldBeFalse();
            body.RootElement.GetProperty("status").GetString().ShouldBe("invalid");
            body.RootElement.GetProperty("errorCode").GetString().ShouldBe("tracker.unavailable");
        }

        // and it recovers
        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "UPDATE planner.tracker_connection SET base_url = 'https://demo.fake.local' WHERE id = {0}", connectionId));
        using (var body = await (await PostAsync($"/api/v1/connections/{connectionId}/test", user.AccessToken)).ReadJsonAsync())
        {
            body.RootElement.GetProperty("ok").GetBoolean().ShouldBeTrue();
            body.RootElement.GetProperty("status").GetString().ShouldBe("active");
        }
    }

    [DockerFact]
    public async Task ReplaceCredentials_SucceedsAndKeepsTheConnectionUsable()
    {
        var user = await Client.RegisterAsync();
        var connectionId = await CreateConnectionAsync(user.AccessToken, baseUrl: "https://tokens.fake.local", withToken: true);

        var response = await PutAsync($"/api/v1/connections/{connectionId}/credentials", user.AccessToken, new { credentials = new { email = "bob@example.com", token = "another-token" } });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var json = await response.ReadJsonAsync();
        json.RootElement.GetProperty("id").GetGuid().ShouldBe(connectionId);
        json.RootElement.GetProperty("hasCredentials").GetBoolean().ShouldBeTrue();
        json.RootElement.GetProperty("status").GetString().ShouldBe("active");

        // a connection without credentials cannot get any
        var plain = await CreateConnectionAsync(user.AccessToken, baseUrl: "https://plain.fake.local");
        await AssertFieldErrorAsync(
            await PutAsync($"/api/v1/connections/{plain}/credentials", user.AccessToken, new { credentials = new { email = "bob@example.com", token = "t" } }),
            "credentials",
            "not_applicable");
        await AssertFieldErrorAsync(
            await PutAsync($"/api/v1/connections/{connectionId}/credentials", user.AccessToken, new { credentials = new { email = "", token = "" } }),
            "credentials.email",
            "required");
    }

    [DockerFact]
    public async Task Duplicates_AreConflicts()
    {
        var (user, _, connectionId) = await SetUpProjectAsync();

        await AssertProblemAsync(
            await PostAsync("/api/v1/connections", user.AccessToken, new { trackerType = "fake", displayName = "Again", baseUrl = "https://DEMO.fake.local/", authMode = "none" }),
            HttpStatusCode.Conflict,
            "connection.duplicate");
        await AssertProblemAsync(
            await PostAsync("/api/v1/projects", user.AccessToken, new { connectionId, externalProjectId = "10001" }),
            HttpStatusCode.Conflict,
            "project.already_exists");
        await AssertFieldErrorAsync(
            await PostAsync("/api/v1/projects", user.AccessToken, new { connectionId, externalProjectId = "424242" }),
            "externalProjectId",
            "not_found");
        await AssertFieldErrorAsync(
            await PostAsync("/api/v1/projects", user.AccessToken, new { externalProjectId = "10001" }),
            "connectionId",
            "required");
    }

    // ---- 7. deleting connections

    [DockerFact]
    public async Task DeleteConnection_WithProjectIsAConflict_WithoutProjectsIsNoContent()
    {
        var (user, _, linked) = await SetUpProjectAsync();
        var free = await CreateConnectionAsync(user.AccessToken, baseUrl: "https://free.fake.local");

        await AssertProblemAsync(await DeleteAsync($"/api/v1/connections/{linked}", user.AccessToken), HttpStatusCode.Conflict, "connection.in_use");

        var deleted = await DeleteAsync($"/api/v1/connections/{free}", user.AccessToken);
        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var connections = await (await GetAsync("/api/v1/connections", user.AccessToken)).ReadJsonAsync();
        connections.RootElement.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ShouldBe([linked]);
        await AssertProblemAsync(await DeleteAsync($"/api/v1/connections/{free}", user.AccessToken), HttpStatusCode.NotFound, "connection.not_found");
    }

    // ---- paging and audit

    [DockerFact]
    public async Task ListProjects_Paging_IsValidatedAndSortedByName()
    {
        var user = await Client.RegisterAsync();
        var connectionId = await CreateConnectionAsync(user.AccessToken);
        (await CreateProjectAsync(user.AccessToken, connectionId, "10002")).Dispose();
        (await CreateProjectAsync(user.AccessToken, connectionId, "10001")).Dispose();

        using var first = await (await GetAsync("/api/v1/projects?page=1&pageSize=1", user.AccessToken)).ReadJsonAsync();
        first.RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("name").GetString().ShouldBe("Demo Shop");
        first.RootElement.GetProperty("totalCount").GetInt32().ShouldBe(2);
        using var second = await (await GetAsync("/api/v1/projects?page=2&pageSize=1", user.AccessToken)).ReadJsonAsync();
        second.RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("name").GetString().ShouldBe("Small Project");

        await AssertFieldErrorAsync(await GetAsync("/api/v1/projects?pageSize=101", user.AccessToken), "pageSize", "out_of_range");
        await AssertFieldErrorAsync(await GetAsync("/api/v1/projects?page=0", user.AccessToken), "page", "out_of_range");
    }

    [DockerFact]
    public async Task CreateProject_IsAudited_WithoutPersonalDataOrSecrets()
    {
        var (user, projectId, _) = await SetUpProjectAsync();

        var entries = await WithDbAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ProjectId == projectId).ToListAsync(Ct));

        var created = entries.Single(e => e.Action == "project.created");
        created.UserId.ShouldBe(user.UserId);
        created.TargetType.ShouldBe("project");
        created.TargetId.ShouldBe(projectId.ToString());
        JsonSerializer.Serialize(created.Details).ShouldNotContain("@");
    }

    // ---- helpers for request bodies

    private static object CalendarBody(
        string timeZone = "Europe/Kyiv",
        int[]? workDays = null,
        object[]? hours = null,
        string[]? holidays = null)
        => new
        {
            timeZone,
            workDays = workDays ?? [1, 2, 3, 4, 5],
            workHours = hours ?? [new { from = "09:00", to = "18:00" }],
            holidays = holidays ?? [],
        };
}
