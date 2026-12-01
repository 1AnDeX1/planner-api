using Planner.Domain.Auditing;
using Planner.Domain.Common;
using Planner.Domain.Integrations;

namespace Planner.Domain.UnitTests.Integrations;

public class IntegrationAndAuditTests
{
    private static readonly DateTimeOffset T0 = new(2026, 2, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset T1 = T0.AddMinutes(5);

    private static TrackerConnection Connection(string baseUrl = "https://acme.atlassian.net", string name = "Acme Jira")
        => TrackerConnection.Create(Ids.New(), TrackerType.Jira, name, baseUrl, AuthMode.ApiToken, "protected-payload", "cloud-1", T0);

    [Theory]
    [InlineData("https://Acme.Atlassian.NET/", "https://acme.atlassian.net")]
    [InlineData("HTTPS://acme.atlassian.net", "https://acme.atlassian.net")]
    [InlineData("https://acme.atlassian.net:443", "https://acme.atlassian.net")]
    [InlineData("http://localhost:8080/", "http://localhost:8080")]
    [InlineData("https://dev.azure.com/Org/", "https://dev.azure.com/Org")]
    [InlineData("  https://acme.atlassian.net//  ", "https://acme.atlassian.net")]
    [InlineData("https://user:secret@acme.atlassian.net/?x=1#frag", "https://acme.atlassian.net")]
    public void Create_NormalizesBaseUrl(string input, string expected)
        => Connection(input).BaseUrl.ShouldBe(expected);

    [Theory]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    [InlineData("ftp://acme.atlassian.net")]
    [InlineData("")]
    public void Create_InvalidBaseUrl_Throws(string input)
        => Should.Throw<DomainException>(() => Connection(input));

    [Fact]
    public void Create_DisplayName_IsTrimmedAndBounded()
    {
        Connection(name: "  Acme  ").DisplayName.ShouldBe("Acme");
        Should.Throw<DomainException>(() => Connection(name: " "));
        Should.Throw<DomainException>(() => Connection(name: new string('x', 101)));
        Connection(name: new string('x', 100)).DisplayName.Length.ShouldBe(100);
    }

    [Fact]
    public void Create_StartsActiveWithTimestamps()
    {
        var connection = Connection();

        connection.Status.ShouldBe(ConnectionStatus.Active);
        connection.CreatedAt.ShouldBe(T0);
        connection.UpdatedAt.ShouldBe(T0);
        connection.LastCheckedAt.ShouldBeNull();
        connection.EncryptedCredentials.ShouldBe("protected-payload");
    }

    [Fact]
    public void Create_WithoutCredentials_Throws()
        => Should.Throw<DomainException>(() =>
            TrackerConnection.Create(Ids.New(), TrackerType.Fake, "Demo", "https://demo.local", AuthMode.None, " ", null, T0));

    [Fact]
    public void StatusMethods_ChangeStatusAndTimestamps()
    {
        var connection = Connection();

        connection.MarkChecked(T1);
        connection.LastCheckedAt.ShouldBe(T1);

        connection.MarkInvalid(T1);
        connection.Status.ShouldBe(ConnectionStatus.Invalid);

        connection.ReplaceCredentials("new-payload", T1.AddMinutes(1));
        connection.Status.ShouldBe(ConnectionStatus.Active);
        connection.EncryptedCredentials.ShouldBe("new-payload");
        connection.UpdatedAt.ShouldBe(T1.AddMinutes(1));

        connection.Revoke(T1.AddMinutes(2));
        connection.Status.ShouldBe(ConnectionStatus.Revoked);
    }

    [Fact]
    public void CredentialsUpdatedAt_IsSetByAReplacementOfTheCredentialsOnly()
    {
        var connection = Connection();
        connection.MarkChecked(T1);
        connection.SetIssueCreation(true, T1);
        connection.CredentialsUpdatedAt.ShouldBeNull();

        connection.ReplaceCredentials("new-payload", T1.AddMinutes(1));

        connection.CredentialsUpdatedAt.ShouldBe(T1.AddMinutes(1));
        connection.MarkChecked(T1.AddMinutes(2));
        connection.CredentialsUpdatedAt.ShouldBe(T1.AddMinutes(1));
    }

    [Fact]
    public void MarkActive_RestoresAnInvalidConnection_ButNotARevokedOne()
    {
        var connection = Connection();
        connection.MarkInvalid(T1);

        connection.MarkActive(T1.AddMinutes(1));
        connection.Status.ShouldBe(ConnectionStatus.Active);
        connection.UpdatedAt.ShouldBe(T1.AddMinutes(1));

        connection.Revoke(T1.AddMinutes(2));
        connection.MarkActive(T1.AddMinutes(3));
        connection.Status.ShouldBe(ConnectionStatus.Revoked);
    }

    [Fact]
    public void NormalizeBaseUrl_IsTheNormalizationUsedByCreate()
        => TrackerConnection.NormalizeBaseUrl("HTTPS://Acme.atlassian.net/").ShouldBe(Connection("https://acme.atlassian.net").BaseUrl);

    [Fact]
    public void TrackerPerson_Create_StartsActiveAndUnlinked()
    {
        var person = TrackerPerson.Create(Ids.New(), "acc-1", false, T0);

        person.IsActive.ShouldBeTrue();
        person.IsBot.ShouldBeFalse();
        person.LinkedUserId.ShouldBeNull();
        person.AnonymizedAt.ShouldBeNull();
    }

    [Fact]
    public void TrackerPerson_LinkUnlinkDeactivate()
    {
        var person = TrackerPerson.Create(Ids.New(), "acc-1", true, T0);
        var user = Ids.New();

        person.LinkTo(user);
        person.LinkedUserId.ShouldBe(user);
        person.Unlink();
        person.LinkedUserId.ShouldBeNull();
        person.Deactivate();
        person.IsActive.ShouldBeFalse();
        person.IsBot.ShouldBeTrue();
    }

    [Fact]
    public void Anonymize_ReplacesAccountIdWithHashAndCutsEveryLink()
    {
        var person = TrackerPerson.Create(Ids.New(), "acc-1", false, T0);
        person.LinkTo(Ids.New());

        person.Anonymize(T1);

        person.ExternalAccountId.ShouldStartWith("sha256:");
        person.ExternalAccountId.ShouldNotContain("acc-1");
        person.ExternalAccountId.Length.ShouldBe("sha256:".Length + 64);
        person.LinkedUserId.ShouldBeNull();
        person.IsActive.ShouldBeFalse();
        person.AnonymizedAt.ShouldBe(T1);
    }

    [Fact]
    public void Anonymize_IsIdempotent()
    {
        var person = TrackerPerson.Create(Ids.New(), "acc-1", false, T0);
        person.Anonymize(T0);
        var hashed = person.ExternalAccountId;

        person.Anonymize(T1);

        person.ExternalAccountId.ShouldBe(hashed);
        person.AnonymizedAt.ShouldBe(T0);
    }

    [Fact]
    public void Anonymize_SameAccountGivesSameHash()
    {
        var a = TrackerPerson.Create(Ids.New(), "acc-1", false, T0);
        var b = TrackerPerson.Create(Ids.New(), "acc-1", false, T0);

        a.Anonymize(T0);
        b.Anonymize(T0);

        a.ExternalAccountId.ShouldBe(b.ExternalAccountId);
    }

    [Fact]
    public void AuditEntry_Create_StoresEverythingAndHasNoIdYet()
    {
        var user = Ids.New();
        var project = Ids.New();
        var details = new Dictionary<string, object?> { ["reason"] = "anomaly", ["before"] = new Dictionary<string, object?> { ["p50"] = 420 } };

        var entry = AuditEntry.Create(T0, user, project, AuditActions.AnalogExcluded, "analog", "x-1", details, "corr-1");

        entry.Id.ShouldBe(0);
        entry.At.ShouldBe(T0);
        entry.UserId.ShouldBe(user);
        entry.ProjectId.ShouldBe(project);
        entry.Action.ShouldBe("analog.excluded");
        entry.TargetType.ShouldBe("analog");
        entry.TargetId.ShouldBe("x-1");
        entry.CorrelationId.ShouldBe("corr-1");
        entry.Details!["reason"].ShouldBe("anomaly");
    }

    [Theory]
    [InlineData("password")]
    [InlineData("Token")]
    [InlineData("SECRET")]
    [InlineData("credentials")]
    [InlineData("input")]
    public void AuditEntry_ForbiddenDetailKey_Throws(string key)
        => Should.Throw<DomainException>(() => AuditEntry.Create(
            T0, null, null, AuditActions.ProjectCreated, "project", null, new Dictionary<string, object?> { [key] = "x" }, null));

    [Fact]
    public void AuditEntry_ForbiddenKeyInNestedDetails_Throws()
        => Should.Throw<DomainException>(() => AuditEntry.Create(
            T0,
            null,
            null,
            AuditActions.ProjectCreated,
            "project",
            null,
            new Dictionary<string, object?> { ["after"] = new Dictionary<string, object?> { ["password"] = "x" } },
            null));

    [Fact]
    public void AuditEntry_UnknownAction_Throws()
        => Should.Throw<DomainException>(() => AuditEntry.Create(T0, null, null, "nope.nope", "project", null, null, null));

    [Fact]
    public void AuditActions_ExcludeSprintForecastAndAreUnique()
    {
        AuditActions.All.ShouldNotContain("sprint_forecast.created");
        AuditActions.All.Distinct().Count().ShouldBe(AuditActions.All.Count);
        // Plan 16 replaced the reserved sprint_forecast.created with the three actions of a sprint plan.
        AuditActions.All.ShouldContain("sprint_plan.created");
        AuditActions.All.ShouldContain("sprint_plan.updated");
        AuditActions.All.ShouldContain("sprint_plan.deleted");
        AuditActions.All.ShouldContain("sync.schedule_changed"); // plan 18
        AuditActions.All.Count.ShouldBe(25);
        AuditActions.All.ShouldNotContain("status_mapping.changed");
        AuditActions.All.ShouldNotContain("calendar.changed");
    }
}
