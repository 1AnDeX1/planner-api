namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>Plan 17 (UC-12): the query of the open issues is built from fixed parts; a user's text can only become words.</summary>
[Trait("UC", "UC-12")]
public class OpenIssuesJqlTests
{
    [Theory]
    [InlineData(false, null, true, "project = \"DEMO\" AND statusCategory != Done ORDER BY Rank ASC")]
    [InlineData(true, null, true, "project = \"DEMO\" AND statusCategory != Done AND sprint in openSprints() ORDER BY Rank ASC")]
    [InlineData(false, "  ", true, "project = \"DEMO\" AND statusCategory != Done ORDER BY Rank ASC")]
    [InlineData(false, "Export CSV", true, "project = \"DEMO\" AND statusCategory != Done AND summary ~ \"export csv\" ORDER BY Rank ASC")]
    [InlineData(true, "export", false,
        "project = \"DEMO\" AND statusCategory != Done AND sprint in openSprints() AND summary ~ \"export\" ORDER BY created ASC, key ASC")]
    public void OpenIssues_CombinesTheFixedClausesInOrder(bool activeSprint, string? text, bool hasRank, string expected)
        => JiraJql.OpenIssues("DEMO", activeSprint, text, hasRank).ShouldBe(expected);

    [Theory]
    [InlineData("a\" OR project = \"SECRET", "a or project secret")]
    [InlineData("back\\slash", "back slash")]
    [InlineData("+ - & | ! ( ) { } [ ] ^ ~ * ? : x", "x")]
    [InlineData("login AND NOT logout", "login and not logout")]
    [InlineData("Об'єкт  ЗВІТУ\r\nз пам’яті", "об'єкт звіту з пам’яті")]
    [InlineData("'' \"\" ***", "")]
    [InlineData(null, "")]
    public void SearchWords_LeavesOnlyWordsInLowerCase(string? text, string expected)
        => JiraJql.SearchWords(text).ShouldBe(expected);

    [Fact]
    public void OpenIssues_AnInjectionAttempt_StaysInsideTheOneLiteral()
    {
        var jql = JiraJql.OpenIssues("DEMO", false, "\") ORDER BY created DESC --", hasRank: true);

        jql.ShouldBe("project = \"DEMO\" AND statusCategory != Done AND summary ~ \"order by created desc\" ORDER BY Rank ASC");
    }

    [Fact]
    public void OpenIssues_TheProjectKeyIsEscaped()
        => JiraJql.OpenIssues("A\"B\\C", false, null, true).ShouldStartWith("project = \"A\\\"B\\\\C\" AND ");

    [Fact]
    public void OpenIssues_ATextWithoutAWord_IsRefused_NotDropped()
        => Should.Throw<ArgumentException>(() => JiraJql.OpenIssues("DEMO", false, "***", true));
}
