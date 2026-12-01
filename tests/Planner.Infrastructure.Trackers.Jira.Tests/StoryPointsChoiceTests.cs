using System.Text.Json;
using Planner.Infrastructure.Trackers.Jira.Api;
using Planner.Infrastructure.Trackers.Jira.Fields;
using Planner.Infrastructure.Trackers.Jira.Mapping;
using Planner.Infrastructure.Trackers.Jira.Tests.Support;

namespace Planner.Infrastructure.Trackers.Jira.Tests;

/// <summary>
/// Plan 22: a site can have both Story Points fields ("Story point estimate" of team-managed projects, "Story Points" of company-managed
/// ones, seen on a live site where the board of a company-managed project estimates with the latter).
/// </summary>
public class StoryPointsChoiceTests
{
    private static readonly StoryPointsField Estimate = new("customfield_10016", "Story point estimate");
    private static readonly StoryPointsField Points = new("customfield_10038", "Story Points");
    private static readonly IReadOnlyList<StoryPointsField> Both = [Estimate, Points];

    private static JsonElement Fields(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JiraChangeHistory Edit(StoryPointsField field, bool withFieldId = true)
        => B.History("1", "2026-03-01T09:00:00.000+0000", B.Item(field.Name!, withFieldId ? field.Id : null, null, "3.0", null, null));

    [Theory]
    [InlineData("""{"customfield_10038": 5.0}""", "customfield_10038")]
    [InlineData("""{"customfield_10016": null, "customfield_10038": 5}""", "customfield_10038")]
    [InlineData("""{"customfield_10016": 8, "customfield_10038": null}""", "customfield_10016")]
    [InlineData("""{"customfield_10016": 8, "customfield_10038": 5}""", "customfield_10016")]
    [InlineData("""{}""", "customfield_10016")]
    public void TheFieldThatHasAValue_IsChosen(string fields, string expected)
        => JiraStoryPointsChoice.Choose(Both, Fields(fields), [])!.Id.ShouldBe(expected);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutAValueNow_TheFieldTheHistoryMentions_IsChosen(bool withFieldId)
        => JiraStoryPointsChoice.Choose(Both, Fields("{}"), [Edit(Points, withFieldId)]).ShouldBe(Points);

    [Fact]
    public void AValueNow_ComesBeforeTheHistoryOfTheOtherField()
        => JiraStoryPointsChoice.Choose(Both, Fields("""{"customfield_10038": 2}"""), [Edit(Estimate)]).ShouldBe(Points);

    [Fact]
    public void NoCandidate_IsNone() => JiraStoryPointsChoice.Choose([], Fields("{}"), []).ShouldBeNull();

    [Fact]
    public void TheChangesOfTheOtherField_AreNotStoryPoints()
    {
        var history = new[] { Edit(Estimate), Edit(Points) with { Id = "2" } };

        var normalized = JiraChangelogNormalizer.Normalize(history, new NormalizationContext(Points, []));

        normalized.Changes.ShouldHaveSingleItem().FieldId.ShouldBe(Points.Id);
    }
}
