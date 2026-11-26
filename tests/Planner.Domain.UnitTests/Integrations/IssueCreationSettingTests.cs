using Planner.Domain.Auditing;
using Planner.Domain.Integrations;

namespace Planner.Domain.UnitTests.Integrations;

/// <summary>Plan 15: the creation of issues is off until the owner of a connection switches it on.</summary>
[Trait("UC", "UC-10")]
public class IssueCreationSettingTests
{
    private static readonly DateTimeOffset Then = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    private static TrackerConnection Connection()
        => TrackerConnection.Create(Guid.NewGuid(), TrackerType.Jira, "Acme", "https://acme.atlassian.net", AuthMode.ApiToken, "protected", null, Then);

    [Fact]
    public void ANewConnection_DoesNotAllowTheCreationOfIssues()
        => Connection().AllowIssueCreation.ShouldBeFalse();

    [Fact]
    public void SetIssueCreation_SaysWhetherSomethingChanged_AndMovesTheUpdateMomentOnlyThen()
    {
        var connection = Connection();
        var later = Then.AddHours(1);

        connection.SetIssueCreation(false, later).ShouldBeFalse();
        connection.UpdatedAt.ShouldBe(Then);

        connection.SetIssueCreation(true, later).ShouldBeTrue();
        connection.AllowIssueCreation.ShouldBeTrue();
        connection.UpdatedAt.ShouldBe(later);

        connection.SetIssueCreation(true, later.AddHours(1)).ShouldBeFalse();
        connection.UpdatedAt.ShouldBe(later);

        connection.SetIssueCreation(false, later.AddHours(2)).ShouldBeTrue();
        connection.AllowIssueCreation.ShouldBeFalse();
    }

    [Fact]
    public void ReplacingTheCredentials_KeepsTheSetting()
    {
        var connection = Connection();
        connection.SetIssueCreation(true, Then);

        connection.ReplaceCredentials("other", Then.AddDays(1));

        connection.AllowIssueCreation.ShouldBeTrue();
    }

    [Theory]
    [InlineData("connection.issue_creation_enabled")]
    [InlineData("connection.issue_creation_disabled")]
    [InlineData("forecast.issue_created")]
    public void TheNewActions_AreKnownToTheAuditLog(string action)
        => AuditActions.All.ShouldContain(action);
}
