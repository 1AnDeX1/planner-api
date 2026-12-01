using System.Text;
using System.Text.Json.Nodes;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Domain.Integrations;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;
using Planner.Infrastructure.Trackers.Jira.TestSupport;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>Plan 08, test 7: the connection, the mapping of failures, the header and the secrets.</summary>
[Trait("UC", "UC-01")]
public class ConnectionTests
{
    private const string Email = "planner@example.com";
    private const string Token = "tok-secret-0123456789";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TestConnection_Success_ReportsTheSiteTitleAndTheCloudId_AndNothingAboutThePerson()
    {
        using var stub = new StubJira().WithConnectionBasics();
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.IsSuccess.ShouldBeTrue(result.Error?.Code);
        result.Value.ShouldBe(new ConnectionCheck("0a1b2c3d-4e5f-6789-abcd-ef0123456789", "Example Corp Jira"));
        typeof(ConnectionCheck).GetProperties().Select(property => property.Name).Order().ShouldBe(["ExternalTenantId", "SiteName"]);
        result.Value.ToString().ShouldNotContain("Olena");
        result.Value.ToString().ShouldNotContain("@");
    }

    [Fact]
    public async Task TestConnection_SendsExactlyBasicBase64OfEmailColonToken_AndTheTenantRequestCarriesNoCredentials()
    {
        using var stub = new StubJira().WithConnectionBasics();
        using var harness = Harness.Create();

        await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url, Email, Token), Ct);

        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Email}:{Token}"));
        stub.Requests.Where(request => request.Path.StartsWith("/rest/", StringComparison.Ordinal)).ShouldAllBe(request => request.Header("Authorization") == expected);
        stub.Requests.Single(request => request.Path == "/_edge/tenant_info").Header("Authorization").ShouldBeNull();
        stub.Requests.ShouldAllBe(request => request.Header("Accept") == "application/json" && request.Header("User-Agent")!.StartsWith("Planner/", StringComparison.Ordinal));
        stub.Requests.ShouldAllBe(request => request.Method == "GET");
    }

    [Fact]
    public async Task TestConnection_WithoutACloudId_StillSucceeds()
    {
        using var stub = new StubJira().WithConnectionBasics().OnJson("GET", "/_edge/tenant_info", 404, new JsonObject());
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.Value.ShouldBe(new ConnectionCheck(null, "Example Corp Jira"));
    }

    public static TheoryData<int, string?, string> Failures => new()
    {
        { 401, null, "tracker.credentials_rejected" },
        { 403, null, "tracker.permission_denied" },
        { 403, "AUTHENTICATION_DENIED", "tracker.credentials_rejected" },
        { 404, null, "tracker.not_found" },
        { 500, null, "tracker.unavailable" },
        { 400, null, "tracker.bad_response" },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task TestConnection_Failure_MapsToTheAgreedCode_AndNeverToUnauthorizedOrForbidden(int status, string? loginReason, string code)
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/myself", status, new JsonObject { ["message"] = "body that must not matter" }, loginReason is null ? [] : [("X-Seraph-LoginReason", loginReason)]);
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe(code);
        result.Error.Type.ShouldNotBe(ErrorType.Unauthorized);
        result.Error.Type.ShouldNotBe(ErrorType.Forbidden);
        result.Error.Message.ShouldBeNull("a message could carry the body of the answer");
    }

    [Theory]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task TestConnection_ServerErrorsThatAreRetried_EndAsUnavailable_AfterFourAttempts(int status)
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/myself", status, new JsonObject(), ("Retry-After", "0"));
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
        stub.Count("GET", "/rest/api/3/myself").ShouldBe(4);
    }

    [Fact]
    public async Task TestConnection_ABodyThatIsNotJson_IsABadResponse()
    {
        using var stub = new StubJira().OnText("GET", "/rest/api/3/myself", 200, "<html><body>Log in to continue</body></html>");
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.Error!.Code.ShouldBe("tracker.bad_response");
    }

    [Theory]
    [InlineData("""[1, 2, 3]""")]
    [InlineData("""not json at all""")]
    [InlineData("")]
    public async Task TestConnection_JsonOfAnotherShape_OrNoBody_IsABadResponse(string body)
    {
        using var stub = new StubJira().OnText("GET", "/rest/api/3/myself", 200, body, "application/json");
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.Error!.Code.ShouldBe("tracker.bad_response");
    }

    [Fact]
    public async Task TestConnection_ATimeout_IsUnavailable()
    {
        // No attempt is answered while it is under way: only its time limit (on the pumped clock) can end it.
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stub = new StubJira().WithConnectionBasics().OnAsync("GET", "/rest/api/3/myself", async _ =>
        {
            await answer.Task;
            return JiraDatasetServer.Json(200, new JsonObject());
        });
        using var harness = Harness.Create(options => options.RequestTimeoutSeconds = 1, fakeTime: true);
        await using var pump = FakeTimePump.Start(harness.Time!);

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
        answer.SetResult();
    }

    [Fact]
    public async Task TestConnection_NobodyListening_IsUnavailable()
    {
        using var harness = Harness.Create(fakeTime: true);
        await using var pump = FakeTimePump.Start(harness.Time!);

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection("http://127.0.0.1:1"), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
    }

    [Fact]
    public async Task TestConnection_AnAddressThatIsNotAnAddress_IsUnavailable()
    {
        using var harness = Harness.Create();

        var result = await harness.Adapter.TestConnectionAsync(Harness.Connection("not an address"), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
    }

    [Fact]
    public async Task TestConnection_CredentialsWithoutATokenOrEmail_AreRejectedWithoutAnyRequest()
    {
        using var stub = new StubJira().WithConnectionBasics();
        using var harness = Harness.Create();

        var none = await harness.Adapter.TestConnectionAsync(new ConnectionInfo(TrackerType.Jira, stub.Url, null, new NoCredentials()), Ct);
        var empty = await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url, Email, string.Empty), Ct);

        none.Error!.Code.ShouldBe("tracker.credentials_rejected");
        empty.Error!.Code.ShouldBe("tracker.credentials_rejected");
        stub.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task TestConnection_Cancelled_Throws_AndIsNotAResult()
    {
        using var stub = new StubJira().WithConnectionBasics();
        using var harness = Harness.Create();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url), cancelled.Token));
    }

    [Fact]
    public async Task TheSecrets_NeverAppearInALogRecord_AnException_OrAToString()
    {
        using var stub = new StubJira().WithConnectionBasics().WithProject().WithFields().WithIssueFixtures();
        using var harness = Harness.Create();
        var connection = Harness.Connection(stub.Url, Email, Token);

        await harness.Adapter.TestConnectionAsync(connection, Ct);
        await harness.Adapter.GetIssuesWithHistoryAsync(connection, "DEMO", ["10001", "10002", "10666"], Ct);
        await harness.Adapter.TestConnectionAsync(Harness.Connection(stub.Url, "rejected@example.com", Token), Ct);

        var header = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Email}:{Token}"));
        harness.Logs.Records.ShouldNotBeEmpty("the log must have something in it, or this proves nothing");
        foreach (var record in harness.Logs.Records)
        {
            record.ShouldNotContain(Token);
            record.ShouldNotContain(Email);
            record.ShouldNotContain(header);
            record.ShouldNotContain("Basic ");
            record.ShouldNotContain("Authorization");
        }

        connection.ToString().ShouldNotContain(Token);
        connection.Credentials.ToString().ShouldNotContain(Token);
        connection.Credentials.ToString().ShouldNotContain(Email);
    }

    [Fact]
    public async Task TheLog_HasTheMethodThePathAndTheStatus_ButNeverTheQueryOrTheBody()
    {
        using var stub = new StubJira().OnJson("GET", "/rest/api/3/user/search", 200, new JsonArray());
        using var harness = Harness.Create();

        await harness.Adapter.FindPersonsAsync(Harness.Connection(stub.Url), "Olena Kovalenko", Ct);

        harness.Logs.Records.ShouldContain(record => record.Contains("GET /rest/api/3/user/search -> 200", StringComparison.Ordinal));
        harness.Logs.Records.ShouldAllBe(record => !record.Contains("Olena", StringComparison.Ordinal) && !record.Contains("query=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_OfAnyMethod_IsNotAResult()
    {
        using var stub = new StubJira().WithConnectionBasics().WithProject().WithFields().WithIssueFixtures();
        using var harness = Harness.Create();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var connection = Harness.Connection(stub.Url);

        await Should.ThrowAsync<OperationCanceledException>(() => harness.Adapter.ListProjectsAsync(connection, cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => harness.Adapter.ListCompletedIssueIdsAsync(connection, "DEMO", null, null, cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => harness.Adapter.GetIssuesWithHistoryAsync(connection, "DEMO", ["10001"], cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => harness.Adapter.GetIssueByKeyAsync(connection, "DEMO", "DEMO-1", cancelled.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => harness.Adapter.FindPersonsAsync(connection, "Olena", cancelled.Token));
        stub.Requests.ShouldBeEmpty();
    }
}
