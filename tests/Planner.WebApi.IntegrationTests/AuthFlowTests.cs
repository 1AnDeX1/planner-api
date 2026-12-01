using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Planner.Domain.Integrations;
using Planner.Domain.Projects;
using Planner.Infrastructure.Persistence;
using Planner.WebApi.IntegrationTests.TestSupport;

namespace Planner.WebApi.IntegrationTests;

[Trait("UC", "UC-08")]
public class AuthFlowTests : IClassFixture<DatabaseApiFactory>
{
    private readonly DatabaseApiFactory _factory;

    public AuthFlowTests(DatabaseApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DockerFact]
    public async Task Session_RegisterMeLogoutLoginRefreshRefresh()
    {
        var client = _factory.CreateClient();
        var email = ApiHelpers.NewEmail();

        // register
        var register = await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password = ApiHelpers.DefaultPassword, displayName = "Ann" }, Ct);
        register.StatusCode.ShouldBe(HttpStatusCode.Created);
        using (var body = await register.ReadJsonAsync())
        {
            body.RootElement.GetProperty("tokenType").GetString().ShouldBe("Bearer");
            body.RootElement.GetProperty("accessToken").GetString().ShouldNotBeNullOrWhiteSpace();
            body.RootElement.GetProperty("expiresAt").GetString().ShouldEndWith("Z");
            body.RootElement.GetProperty("user").GetProperty("displayName").GetString().ShouldBe("Ann");
            body.RootElement.TryGetProperty("refreshToken", out _).ShouldBeFalse("the refresh token travels only in the cookie");
        }

        register.RefreshCookieValue().ShouldNotBeNullOrEmpty();
        using var registerBody = await register.ReadJsonAsync();
        var access = registerBody.RootElement.GetProperty("accessToken").GetString()!;

        // /me: a new user belongs to no project
        var me = await client.GetAsync("/api/v1/me", access);
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        using (var meBody = await me.ReadJsonAsync())
        {
            meBody.RootElement.GetProperty("displayName").GetString().ShouldBe("Ann");
            meBody.RootElement.GetProperty("memberships").GetArrayLength().ShouldBe(0);
            meBody.RootElement.GetProperty("id").GetGuid().ShouldNotBe(Guid.Empty);
        }

        // logout: the cookie is cleared; the access token lives until it expires, the refresh token is dead
        var logout = await client.PostAsync("/api/v1/auth/logout", content: null, Ct);
        logout.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        logout.RefreshCookieValue().ShouldBe(string.Empty);
        (await client.GetAsync("/api/v1/me", access)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var refreshAfterLogout = await client.PostAsync("/api/v1/auth/refresh", content: null, Ct);
        refreshAfterLogout.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using (var problem = await refreshAfterLogout.ReadJsonAsync())
        {
            problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.invalid_refresh_token");
        }

        // login, then two refreshes: the token rotates every time
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = ApiHelpers.DefaultPassword }, Ct);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        var firstCookie = login.RefreshCookieValue();
        firstCookie.ShouldNotBeNullOrEmpty();

        var refresh1 = await client.PostAsync("/api/v1/auth/refresh", content: null, Ct);
        refresh1.StatusCode.ShouldBe(HttpStatusCode.OK);
        var secondCookie = refresh1.RefreshCookieValue();
        secondCookie.ShouldNotBeNullOrEmpty();
        secondCookie.ShouldNotBe(firstCookie);
        using (var refreshed = await refresh1.ReadJsonAsync())
        {
            (await client.GetAsync("/api/v1/me", refreshed.RootElement.GetProperty("accessToken").GetString())).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var refresh2 = await client.PostAsync("/api/v1/auth/refresh", content: null, Ct);
        refresh2.StatusCode.ShouldBe(HttpStatusCode.OK);
        refresh2.RefreshCookieValue().ShouldNotBe(secondCookie);
    }

    [DockerFact]
    public async Task Refresh_WithoutCookie_Returns401InvalidRefreshTokenAndClearsTheCookie()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsync("/api/v1/auth/refresh", content: null, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.invalid_refresh_token");
        problem.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrEmpty();
        response.RefreshCookieValue().ShouldBe(string.Empty);
    }

    [DockerFact]
    public async Task Refresh_WithAGarbageCookie_Returns401AndClearsIt()
    {
        var client = _factory.CreateClient(new() { HandleCookies = false });
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/refresh");
        request.Headers.Add("Cookie", "planner_rt=not-a-real-token");

        var response = await client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.RefreshCookieValue().ShouldBe(string.Empty);
    }

    [DockerFact]
    public async Task Logout_WithoutCookie_StillReturns204()
    {
        var client = _factory.CreateClient();

        (await client.PostAsync("/api/v1/auth/logout", content: null, Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [DockerFact]
    public async Task RefreshCookie_HasHardenedAttributes()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/register",
            new { email = ApiHelpers.NewEmail(), password = ApiHelpers.DefaultPassword, displayName = "Ann" },
            Ct);

        var cookie = response.RefreshSetCookie()!.ToLowerInvariant();
        cookie.ShouldContain("httponly");
        cookie.ShouldContain("samesite=lax");
        cookie.ShouldContain("path=/api/v1/auth");
        cookie.ShouldContain("expires=");
        cookie.ShouldNotContain("secure", Case.Insensitive, "plain http development turns the flag off");
    }

    [DockerFact]
    public async Task Login_RefreshCookie_ExpiresInAboutFourteenDays()
    {
        var client = _factory.CreateClient();
        var user = await client.RegisterAsync();

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password }, Ct);

        var expires = login.RefreshSetCookie()!.Split(';').Select(p => p.Trim()).Single(p => p.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..];
        var expiresAt = DateTimeOffset.Parse(expires, System.Globalization.CultureInfo.InvariantCulture);
        (expiresAt - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromDays(13.9), TimeSpan.FromDays(14.1));
    }

    [DockerFact]
    public async Task Register_DuplicateEmail_Returns409()
    {
        var client = _factory.CreateClient();
        var user = await client.RegisterAsync();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = user.Email.ToUpperInvariant(), password = ApiHelpers.DefaultPassword, displayName = "Again" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.email_taken");
    }

    [DockerFact]
    public async Task Login_WrongPasswordAndUnknownUser_BothReturn401InvalidCredentials()
    {
        var client = _factory.CreateClient();
        var user = await client.RegisterAsync();

        var wrong = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = "wrong password!!" }, Ct);
        var unknown = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = ApiHelpers.NewEmail(), password = ApiHelpers.DefaultPassword }, Ct);

        foreach (var response in new[] { wrong, unknown })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            using var problem = await response.ReadJsonAsync();
            problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.invalid_credentials");
            response.RefreshCookieValue().ShouldBeNull("a failed login sets no cookie");
        }
    }

    [DockerFact]
    public async Task Login_AfterFiveWrongPasswords_ReturnsLockedOut()
    {
        var client = _factory.CreateClient();
        var user = await client.RegisterAsync();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = "wrong password!!" }, Ct);
        }

        var locked = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password }, Ct);

        locked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var problem = await locked.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.locked_out");
    }

    // ---- /me

    [DockerFact]
    public async Task Me_ListsMembershipsWithCamelCaseRoles()
    {
        var client = _factory.CreateClient();
        var ann = await client.RegisterAsync(displayName: "Ann");
        var bob = await client.RegisterAsync(displayName: "Bob");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var connection = TrackerConnection.Create(ann.UserId, TrackerType.Fake, "Demo", "https://demo.local", AuthMode.None, "protected", null, DateTimeOffset.UtcNow);
            db.TrackerConnections.Add(connection);
            var lead = Project.Create(connection.Id, "1", "ALPHA", "Alpha", ann.UserId, DateTimeOffset.UtcNow);
            var other = Project.Create(connection.Id, "2", "BETA", "Beta", bob.UserId, DateTimeOffset.UtcNow);
            other.AddMember(ann.UserId, ProjectRole.Developer, bob.UserId, DateTimeOffset.UtcNow);
            db.Projects.AddRange(lead, other);
            await db.SaveChangesAsync(Ct);
        }

        var me = await client.GetAsync("/api/v1/me", ann.AccessToken);

        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var body = await me.ReadJsonAsync();
        var memberships = body.RootElement.GetProperty("memberships").EnumerateArray()
            .Select(m => (m.GetProperty("projectName").GetString(), m.GetProperty("role").GetString()))
            .ToArray();
        memberships.ShouldBe([("Alpha", "teamLead"), ("Beta", "developer")]);
        body.RootElement.GetProperty("memberships")[0].GetProperty("projectId").GetGuid().ShouldNotBe(Guid.Empty);

        using var bobMe = await (await client.GetAsync("/api/v1/me", bob.AccessToken)).ReadJsonAsync();
        bobMe.RootElement.GetProperty("memberships").EnumerateArray().Select(m => m.GetProperty("projectName").GetString()).ShouldBe(["Beta"]);
    }

    [DockerFact]
    public async Task Me_ForATokenOfAUserWhoDoesNotExist_Returns401()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/me", ApiHelpers.ForgeToken(Guid.NewGuid()));

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("auth.unauthorized");
    }

    [DockerFact]
    public async Task Me_ForADeactivatedUser_Returns401()
    {
        var client = _factory.CreateClient();
        var user = await client.RegisterAsync();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entity = await db.Users.FindAsync([user.UserId], Ct);
            entity!.IsActive = false;
            await db.SaveChangesAsync(Ct);
        }

        (await client.GetAsync("/api/v1/me", user.AccessToken)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- validation format (contract C4)

    [DockerFact]
    public async Task Register_ShortPassword_Returns400WithFieldCodes()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = ApiHelpers.NewEmail(), password = "short", displayName = "Ann" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("validation.failed");
        problem.RootElement.GetProperty("traceId").GetString().ShouldNotBeNullOrEmpty();
        problem.RootElement.GetProperty("errors").GetProperty("password").EnumerateArray().Select(e => e.GetString()).ShouldBe(["password_too_short"]);
    }

    [DockerFact]
    public async Task Register_EveryFieldWrong_ReportsEachFieldCode()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { email = "nope", password = "", displayName = new string('n', 101) }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var problem = await response.ReadJsonAsync();
        var errors = problem.RootElement.GetProperty("errors");
        errors.GetProperty("email").EnumerateArray().Select(e => e.GetString()).ShouldBe(["invalid_format"]);
        errors.GetProperty("password").EnumerateArray().Select(e => e.GetString()).ShouldBe(["required"]);
        errors.GetProperty("displayName").EnumerateArray().Select(e => e.GetString()).ShouldBe(["too_long"]);
    }

    [DockerFact]
    public async Task Register_MissingFields_AreReportedAsRequired()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("validation.failed");
        foreach (var field in new[] { "email", "password", "displayName" })
        {
            problem.RootElement.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()).ShouldBe(["required"]);
        }
    }

    [DockerFact]
    public async Task Login_MissingFields_AreReportedAsRequired()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("errors").GetProperty("email").EnumerateArray().Select(e => e.GetString()).ShouldBe(["required"]);
        problem.RootElement.GetProperty("errors").GetProperty("password").EnumerateArray().Select(e => e.GetString()).ShouldBe(["required"]);
    }

    [DockerFact]
    public async Task Register_MalformedJson_Returns400()
    {
        var client = _factory.CreateClient();
        using var content = new StringContent("{ not json", System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/api/v1/auth/register", content, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var problem = await response.ReadJsonAsync();
        problem.RootElement.GetProperty("code").GetString().ShouldBe("validation.failed");
    }

    // ---- secrets stay out of the logs

    [DockerFact]
    public async Task Logs_NeverContainPasswordsTokensOrEmails()
    {
        var client = _factory.CreateClient();
        var mark = _factory.Logs.Mark();
        var password = "Un1que-Passw0rd-" + Guid.NewGuid().ToString("N");
        var email = ApiHelpers.NewEmail();

        var register = await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password, displayName = "Secret Sam" }, Ct);
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password }, Ct);
        await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = password + "-wrong" }, Ct);
        await client.PostAsJsonAsync("/api/v1/auth/register", new { email, password, displayName = "Again" }, Ct);
        var refresh = await client.PostAsync("/api/v1/auth/refresh", content: null, Ct);

        using var registerBody = await register.ReadJsonAsync();
        using var loginBody = await login.ReadJsonAsync();
        _factory.Logs.EventsSince(mark).ShouldNotContainSecrets(
            ("password", password),
            ("wrong password", password + "-wrong"),
            ("register access token", registerBody.RootElement.GetProperty("accessToken").GetString()!),
            ("login access token", loginBody.RootElement.GetProperty("accessToken").GetString()!),
            ("register refresh cookie", register.RefreshCookieValue()!),
            ("login refresh cookie", login.RefreshCookieValue()!),
            ("refresh refresh cookie", refresh.RefreshCookieValue()!),
            ("email", email));
    }
}
