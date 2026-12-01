using System.Text.Json;
using FluentValidation;
using Microsoft.Extensions.Options;
using Planner.Application.Abstractions.Trackers;
using Planner.Application.Common;
using Planner.Application.Features.Connections;
using Planner.Application.UnitTests.Fakes;
using Planner.Domain.Integrations;

namespace Planner.Application.UnitTests.Features;

[Trait("UC", "UC-01")]
public class ConnectionTests
{
    private const string Token = "secret-token-123";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CreateConnectionCommand JiraCommand(
        string baseUrl = TrackerWorld.JiraUrl,
        string? displayName = "Acme Jira",
        CredentialsInput? credentials = null,
        TrackerType type = TrackerType.Jira,
        AuthMode authMode = AuthMode.ApiToken)
        => new(type, displayName, baseUrl, authMode, credentials ?? new CredentialsInput("ann@example.com", Token));

    private static CreateConnectionValidator Validator(
        bool enableFake = true,
        string[]? suffixes = null,
        params TrackerType[] available)
    {
        var options = Options.Create(new TrackersOptions
        {
            EnableFake = enableFake,
            Jira = new HostRestrictionOptions { AllowedHostSuffixes = suffixes ?? [] },
        });
        var adapters = new FakeAdapterFactory([.. available.Select(type => new ScriptedTrackerAdapter(type))]);
        return new CreateConnectionValidator(new ConnectionUrlPolicy(options), adapters);
    }

    private static async Task<Dictionary<string, string[]>> ErrorsAsync(CreateConnectionValidator validator, CreateConnectionCommand command)
    {
        var result = await validator.ValidateAsync(command, Ct);
        return result.Errors
            .GroupBy(failure => failure.PropertyName)
            .ToDictionary(group => group.Key, group => group.Select(failure => failure.ErrorCode).Distinct().ToArray());
    }

    // ---- CreateConnection: handler

    [Fact]
    public async Task CreateConnection_Success_StoresCheckedConnectionWithProtectedCredentials()
    {
        var world = new TrackerWorld();

        var result = await world.CreateConnection().HandleAsync(JiraCommand(baseUrl: "https://Acme.Atlassian.net/"), Ct);

        result.IsSuccess.ShouldBeTrue();
        var stored = world.Connections.Items.Single();
        stored.OwnerUserId.ShouldBe(world.UserId);
        stored.BaseUrl.ShouldBe("https://acme.atlassian.net");
        stored.ExternalTenantId.ShouldBe("tenant-1");
        stored.Status.ShouldBe(ConnectionStatus.Active);
        stored.LastCheckedAt.ShouldBe(world.Time.GetUtcNow());
        stored.EncryptedCredentials.ShouldStartWith(FakeSecretProtector.Prefix);
        stored.EncryptedCredentials.ShouldNotContain(Token);

        result.Value.Id.ShouldBe(stored.Id);
        result.Value.HasCredentials.ShouldBeTrue();
        world.Adapter.Seen.Single().Credentials.ShouldBe(new ApiTokenCredentials("ann@example.com", Token));
    }

    [Fact]
    public async Task CreateConnection_AdapterRejectsCredentials_StoresNothingAndReturnsTheTrackerError()
    {
        var world = new TrackerWorld();
        world.Adapter.CheckResult = TrackerErrors.CredentialsRejected();

        var result = await world.CreateConnection().HandleAsync(JiraCommand(), Ct);

        result.Error!.Code.ShouldBe("tracker.credentials_rejected");
        result.Error.Type.ShouldBe(ErrorType.Validation);
        world.Connections.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreateConnection_TrackerDown_IsAnExternalServiceError()
    {
        var world = new TrackerWorld();
        world.Adapter.CheckResult = TrackerErrors.Unavailable();

        var result = await world.CreateConnection().HandleAsync(JiraCommand(), Ct);

        result.Error!.Code.ShouldBe("tracker.unavailable");
        result.Error.Type.ShouldBe(ErrorType.ExternalService);
        world.Connections.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreateConnection_Duplicate_IsAConflictAndTheTrackerIsNotAsked()
    {
        var world = new TrackerWorld();
        world.AddConnection();

        var result = await world.CreateConnection().HandleAsync(JiraCommand(baseUrl: "https://ACME.atlassian.net/"), Ct);

        result.Error!.Code.ShouldBe("connection.duplicate");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        world.Adapter.Seen.ShouldBeEmpty();
        world.Connections.Items.Count.ShouldBe(1);
    }

    [Fact]
    public async Task CreateConnection_SameAddressOfAnotherUser_IsNotADuplicate()
    {
        var world = new TrackerWorld();
        world.AddConnection(owner: Guid.NewGuid());

        var result = await world.CreateConnection().HandleAsync(JiraCommand(), Ct);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task CreateConnection_NoAdapterForTheType_IsNotAvailable()
    {
        var world = new TrackerWorld();

        var result = await world.CreateConnection().HandleAsync(JiraCommand(type: TrackerType.AzureDevOps), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Validation);
        result.Error.FieldErrors!["trackerType"].ShouldBe(["not_available"]);
        world.Connections.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreateConnection_NotSignedIn_IsUnauthorized()
    {
        var world = new TrackerWorld(authenticated: false);

        var result = await world.CreateConnection().HandleAsync(JiraCommand(), Ct);

        result.Error!.Type.ShouldBe(ErrorType.Unauthorized);
    }

    [Fact]
    public async Task CreateConnection_ResponseNeverContainsTheSecrets()
    {
        var world = new TrackerWorld();

        var result = await world.CreateConnection().HandleAsync(JiraCommand(), Ct);

        var json = JsonSerializer.Serialize(result.Value);
        json.ShouldNotContain(Token);
        json.ShouldNotContain("ann@example.com");
        json.ShouldNotContain("EncryptedCredentials");
        json.ShouldNotContain(FakeSecretProtector.Prefix);
    }

    [Fact]
    public async Task CreateConnection_FakeTrackerWithoutCredentials_StoresAnEmptyProtectedPayload()
    {
        var world = new TrackerWorld();
        var fake = new ScriptedTrackerAdapter(TrackerType.Fake);
        var handler = new CreateConnectionHandler(world.CurrentUser, new FakeAdapterFactory(fake), world.Connections, world.Protector, world.Time);

        var result = await handler.HandleAsync(
            new CreateConnectionCommand(TrackerType.Fake, "Demo", "https://demo.fake.local", AuthMode.None, null),
            Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.HasCredentials.ShouldBeFalse();
        world.Protector.Unprotect(world.Connections.Items.Single().EncryptedCredentials).ShouldBe("{}");
        fake.Seen.Single().Credentials.ShouldBeOfType<NoCredentials>();
    }

    // ---- CreateConnection: validation (URL policy, availability, credentials)

    [Theory]
    [InlineData("http://acme.atlassian.net", "must_be_https")]
    [InlineData("https://evil.example.com", "host_not_allowed")]
    [InlineData("https://acme.atlassian.net.evil.com", "host_not_allowed")]
    [InlineData("https://atlassian.net", "host_not_allowed")]
    [InlineData("https://localhost", "host_not_allowed")]
    [InlineData("https://user:pass@acme.atlassian.net", "invalid_format")]
    [InlineData("https://acme.atlassian.net/?next=http://internal", "invalid_format")]
    [InlineData("https://acme.atlassian.net/#fragment", "invalid_format")]
    [InlineData("/relative/path", "invalid_format")]
    [InlineData("ftp://acme.atlassian.net", "invalid_format")]
    [InlineData("not a url", "invalid_format")]
    public async Task Validation_JiraUrlPolicy_RejectsUnsafeAddresses(string baseUrl, string expectedCode)
    {
        var errors = await ErrorsAsync(Validator(available: TrackerType.Jira), JiraCommand(baseUrl: baseUrl));

        errors["baseUrl"].ShouldContain(expectedCode);
    }

    [Theory]
    [InlineData("https://acme.atlassian.net")]
    [InlineData("https://ACME.Atlassian.NET/")]
    [InlineData("https://acme.atlassian.net:443")]
    public async Task Validation_JiraUrlPolicy_AcceptsAtlassianCloud(string baseUrl)
    {
        var errors = await ErrorsAsync(Validator(available: TrackerType.Jira), JiraCommand(baseUrl: baseUrl));

        errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task Validation_ConfiguredSuffixes_ReplaceTheDefault()
    {
        var validator = Validator(suffixes: [".jira.example.org"], available: TrackerType.Jira);

        (await ErrorsAsync(validator, JiraCommand(baseUrl: "https://team.jira.example.org"))).ShouldBeEmpty();
        (await ErrorsAsync(validator, JiraCommand(baseUrl: "https://acme.atlassian.net")))["baseUrl"].ShouldBe(["host_not_allowed"]);
    }

    [Fact]
    public async Task Validation_NoAdapterForTheType_IsNotAvailable()
    {
        var errors = await ErrorsAsync(Validator(), JiraCommand());

        errors["trackerType"].ShouldBe(["not_available"]);
    }

    [Fact]
    public async Task Validation_AzureDevOps_IsNeverAvailable()
    {
        var errors = await ErrorsAsync(
            Validator(available: [TrackerType.Jira, TrackerType.AzureDevOps]),
            JiraCommand(baseUrl: "https://dev.azure.com/org", type: TrackerType.AzureDevOps));

        errors["trackerType"].ShouldBe(["not_available"]);
    }

    [Fact]
    public async Task Validation_FakeTracker_AnyHostWhileEnabled_NotAvailableWhenDisabled()
    {
        var command = new CreateConnectionCommand(TrackerType.Fake, "Demo", "http://anything.example.com:8080", AuthMode.None, null);

        (await ErrorsAsync(Validator(enableFake: true, available: TrackerType.Fake), command)).ShouldBeEmpty();
        (await ErrorsAsync(Validator(enableFake: false, available: TrackerType.Fake), command))["trackerType"].ShouldBe(["not_available"]);
    }

    [Fact]
    public async Task Validation_ApiTokenWithoutCredentials_RequiresThem()
    {
        var command = new CreateConnectionCommand(TrackerType.Jira, "Acme", TrackerWorld.JiraUrl, AuthMode.ApiToken, null);

        var errors = await ErrorsAsync(Validator(available: TrackerType.Jira), command);

        errors["Credentials"].ShouldBe(["required"]);
    }

    [Fact]
    public async Task Validation_ApiTokenWithEmptyParts_ReportsEachField()
    {
        var errors = await ErrorsAsync(Validator(available: TrackerType.Jira), JiraCommand(credentials: new CredentialsInput(" ", null)));

        errors["Credentials.Email"].ShouldBe(["required"]);
        errors["Credentials.Token"].ShouldBe(["required"]);
    }

    [Theory]
    [InlineData(TrackerType.Jira, AuthMode.None)]
    [InlineData(TrackerType.Jira, AuthMode.OAuth)]
    [InlineData(TrackerType.Jira, AuthMode.Pat)]
    public async Task Validation_AuthModeThatTheTrackerCannotUse_IsRejected(TrackerType type, AuthMode mode)
    {
        var errors = await ErrorsAsync(Validator(available: type), JiraCommand(type: type, authMode: mode));

        errors["authMode"].ShouldBe(["unsupported_auth_mode"]);
    }

    [Fact]
    public async Task Validation_MissingFields_AreRequired()
    {
        var errors = await ErrorsAsync(Validator(available: TrackerType.Jira), new CreateConnectionCommand(null, null, null, null, null));

        errors["TrackerType"].ShouldBe(["required"]);
        errors["DisplayName"].ShouldBe(["required"]);
        errors["BaseUrl"].ShouldBe(["required"]);
        errors["AuthMode"].ShouldBe(["required"]);
    }

    [Fact]
    public async Task Validation_DisplayNameTooLong_IsRejected()
    {
        var errors = await ErrorsAsync(Validator(available: TrackerType.Jira), JiraCommand(displayName: new string('x', 101)));

        errors["DisplayName"].ShouldBe(["too_long"]);
    }

    [Fact]
    public void CredentialsToString_NeverPrintsSecrets()
    {
        var text = new CredentialsInput("ann@example.com", Token).ToString() + new ApiTokenCredentials("ann@example.com", Token)
                   + new ConnectionInfo(TrackerType.Jira, TrackerWorld.JiraUrl, null, new ApiTokenCredentials("ann@example.com", Token));

        text.ShouldNotContain(Token);
        text.ShouldNotContain("ann@example.com");
    }

    // ---- ListConnections

    [Fact]
    public async Task ListConnections_ReturnsOnlyTheCallersConnections()
    {
        var world = new TrackerWorld();
        var own = world.AddConnection();
        world.AddConnection(owner: Guid.NewGuid(), baseUrl: "https://other.atlassian.net");
        var handler = new ListConnectionsHandler(world.CurrentUser, world.Queries, world.Adapters);

        var result = await handler.HandleAsync(new ListConnectionsQuery(), Ct);

        result.Value.Select(connection => connection.Id).ShouldBe([own.Id]);
        JsonSerializer.Serialize(result.Value).ShouldNotContain("secret");
    }

    // ---- DeleteConnection

    [Fact]
    public async Task DeleteConnection_Own_RemovesIt()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();

        var result = await world.DeleteConnection().HandleAsync(new DeleteConnectionCommand(connection.Id), Ct);

        result.IsSuccess.ShouldBeTrue();
        world.Connections.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task DeleteConnection_WithProjects_IsInUse()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.Connections.ConnectionsWithProjects.Add(connection.Id);

        var result = await world.DeleteConnection().HandleAsync(new DeleteConnectionCommand(connection.Id), Ct);

        result.Error!.Code.ShouldBe("connection.in_use");
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        world.Connections.Items.Count.ShouldBe(1);
    }

    [Fact]
    public async Task DeleteConnection_ForeignOrUnknown_IsNotFound()
    {
        var world = new TrackerWorld();
        var foreign = world.AddConnection(owner: Guid.NewGuid());

        var foreignResult = await world.DeleteConnection().HandleAsync(new DeleteConnectionCommand(foreign.Id), Ct);
        var unknownResult = await world.DeleteConnection().HandleAsync(new DeleteConnectionCommand(Guid.NewGuid()), Ct);

        foreignResult.Error!.Code.ShouldBe("connection.not_found");
        unknownResult.Error!.Code.ShouldBe("connection.not_found");
        world.Connections.Items.Count.ShouldBe(1);
    }

    // ---- TestConnection

    [Fact]
    public async Task TestConnection_Success_RecordsTheCheckAndReportsOk()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.Time.Advance(TimeSpan.FromMinutes(5));

        var result = await world.TestConnection().HandleAsync(new TestConnectionCommand(connection.Id), Ct);

        result.Value.Ok.ShouldBeTrue();
        result.Value.Status.ShouldBe(ConnectionStatus.Active);
        result.Value.ErrorCode.ShouldBeNull();
        result.Value.CheckedAt.ShouldBe(world.Time.GetUtcNow());
        connection.LastCheckedAt.ShouldBe(world.Time.GetUtcNow());
        world.Adapter.Seen.Single().Credentials.ShouldBe(new ApiTokenCredentials("ann@example.com", Token));
    }

    [Theory]
    [InlineData("tracker.credentials_rejected")]
    [InlineData("tracker.permission_denied")]
    public async Task TestConnection_RejectedCredentials_MarksTheConnectionInvalidWithoutFailingTheRequest(string code)
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.Adapter.CheckResult = code == "tracker.permission_denied" ? TrackerErrors.PermissionDenied() : TrackerErrors.CredentialsRejected();

        var result = await world.TestConnection().HandleAsync(new TestConnectionCommand(connection.Id), Ct);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Ok.ShouldBeFalse();
        result.Value.Status.ShouldBe(ConnectionStatus.Invalid);
        result.Value.ErrorCode.ShouldBe(code);
        connection.Status.ShouldBe(ConnectionStatus.Invalid);
    }

    [Fact]
    public async Task TestConnection_TemporaryFailure_KeepsTheStatus()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.Adapter.CheckResult = TrackerErrors.Unavailable();

        var result = await world.TestConnection().HandleAsync(new TestConnectionCommand(connection.Id), Ct);

        result.Value.Ok.ShouldBeFalse();
        result.Value.Status.ShouldBe(ConnectionStatus.Active);
        result.Value.ErrorCode.ShouldBe("tracker.unavailable");
    }

    [Fact]
    public async Task TestConnection_AfterRejection_ASuccessfulCheckRestoresActive()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        connection.MarkInvalid(world.Time.GetUtcNow());

        var result = await world.TestConnection().HandleAsync(new TestConnectionCommand(connection.Id), Ct);

        result.Value.Status.ShouldBe(ConnectionStatus.Active);
        connection.Status.ShouldBe(ConnectionStatus.Active);
    }

    [Fact]
    public async Task TestConnection_Foreign_IsNotFound()
    {
        var world = new TrackerWorld();
        var foreign = world.AddConnection(owner: Guid.NewGuid());

        var result = await world.TestConnection().HandleAsync(new TestConnectionCommand(foreign.Id), Ct);

        result.Error!.Code.ShouldBe("connection.not_found");
        world.Adapter.Seen.ShouldBeEmpty();
    }

    // ---- ReplaceCredentials

    [Fact]
    public async Task ReplaceCredentials_Success_StoresTheNewProtectedCredentialsAndActivates()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        connection.MarkInvalid(world.Time.GetUtcNow());

        var result = await world.ReplaceCredentials().HandleAsync(
            new ReplaceCredentialsCommand(connection.Id, new CredentialsInput("bob@example.com", "new-token-456")),
            Ct);

        result.IsSuccess.ShouldBeTrue();
        connection.Status.ShouldBe(ConnectionStatus.Active);
        var stored = world.Protector.Unprotect(connection.EncryptedCredentials);
        stored.ShouldContain("new-token-456");
        stored.ShouldNotContain(Token);
        JsonSerializer.Serialize(result.Value).ShouldNotContain("new-token-456");
        world.Adapter.Seen.Single().Credentials.ShouldBe(new ApiTokenCredentials("bob@example.com", "new-token-456"));
    }

    [Fact]
    public async Task ReplaceCredentials_NewCredentialsRejected_KeepsTheOldOnes()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        var before = connection.EncryptedCredentials;
        world.Adapter.CheckResult = TrackerErrors.CredentialsRejected();

        var result = await world.ReplaceCredentials().HandleAsync(
            new ReplaceCredentialsCommand(connection.Id, new CredentialsInput("bob@example.com", "bad-token")),
            Ct);

        result.Error!.Code.ShouldBe("tracker.credentials_rejected");
        connection.EncryptedCredentials.ShouldBe(before);
    }

    [Fact]
    public async Task ReplaceCredentials_Foreign_IsNotFound()
    {
        var world = new TrackerWorld();
        var foreign = world.AddConnection(owner: Guid.NewGuid());

        var result = await world.ReplaceCredentials().HandleAsync(
            new ReplaceCredentialsCommand(foreign.Id, new CredentialsInput("a@b.co", "t")),
            Ct);

        result.Error!.Code.ShouldBe("connection.not_found");
    }

    [Fact]
    public async Task ReplaceCredentials_ConnectionWithoutCredentials_IsNotApplicable()
    {
        var world = new TrackerWorld();
        var demo = TrackerConnection.Create(world.UserId, TrackerType.Jira, "Demo", "https://demo.local", AuthMode.None, world.Protector.Protect("{}"), null, world.Time.GetUtcNow());
        world.Connections.Add(demo);

        var result = await world.ReplaceCredentials().HandleAsync(new ReplaceCredentialsCommand(demo.Id, new CredentialsInput("a@b.co", "t")), Ct);

        result.Error!.FieldErrors!["credentials"].ShouldBe(["not_applicable"]);
    }

    [Fact]
    public async Task ReplaceCredentials_Validation_RequiresBothParts()
    {
        var result = await new ReplaceCredentialsValidator().ValidateAsync(new ReplaceCredentialsCommand(Guid.NewGuid(), new CredentialsInput("", "")), Ct);

        result.Errors.Select(e => (e.PropertyName, e.ErrorCode)).ShouldBe([("Credentials.Email", "required"), ("Credentials.Token", "required")], ignoreOrder: true);
    }

    // ---- ListConnectionProjects

    [Fact]
    public async Task ListConnectionProjects_MarksAlreadyLinkedProjects()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.AddProject(connection);

        var result = await world.ListConnectionProjects().HandleAsync(new ListConnectionProjectsQuery(connection.Id, null), Ct);

        result.Value.ShouldBe(
        [
            new ConnectionProjectDto("10001", "DEMO", "Demo Shop", true),
            new ConnectionProjectDto("10002", "SMALL", "Small Project", false),
        ]);
    }

    [Theory]
    [InlineData("small", "SMALL")]
    [InlineData("DEM", "DEMO")]
    [InlineData("shop", "DEMO")]
    [InlineData("  project ", "SMALL")]
    public async Task ListConnectionProjects_FilterMatchesKeyOrNameIgnoringCase(string q, string expectedKey)
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();

        var result = await world.ListConnectionProjects().HandleAsync(new ListConnectionProjectsQuery(connection.Id, q), Ct);

        result.Value.Select(project => project.Key).ShouldBe([expectedKey]);
    }

    [Fact]
    public async Task ListConnectionProjects_Foreign_IsNotFoundAndTheTrackerIsNotAsked()
    {
        var world = new TrackerWorld();
        var foreign = world.AddConnection(owner: Guid.NewGuid());

        var result = await world.ListConnectionProjects().HandleAsync(new ListConnectionProjectsQuery(foreign.Id, null), Ct);

        result.Error!.Code.ShouldBe("connection.not_found");
        world.Adapter.Seen.ShouldBeEmpty();
    }

    [Fact]
    public async Task ListConnectionProjects_TrackerFailure_IsReturnedAsIs()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.Adapter.ProjectsResult = TrackerErrors.RateLimited();

        var result = await world.ListConnectionProjects().HandleAsync(new ListConnectionProjectsQuery(connection.Id, null), Ct);

        result.Error!.Code.ShouldBe("tracker.rate_limited");
        result.Error.Type.ShouldBe(ErrorType.ExternalService);
    }

    [Fact]
    public async Task ListConnectionProjects_ReturnsAtMostTwoHundred()
    {
        var world = new TrackerWorld();
        var connection = world.AddConnection();
        world.Adapter.ProjectsResult = Result.Success<IReadOnlyList<TrackerProject>>(
            [.. Enumerable.Range(1, 250).Select(i => new TrackerProject(i.ToString(System.Globalization.CultureInfo.InvariantCulture), FormattableString.Invariant($"P{i}"), FormattableString.Invariant($"Project {i}")))]);

        var result = await world.ListConnectionProjects().HandleAsync(new ListConnectionProjectsQuery(connection.Id, null), Ct);

        result.Value.Count.ShouldBe(200);
    }
}
