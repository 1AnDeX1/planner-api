using Planner.Domain.Projects;

namespace Planner.Domain.UnitTests.Projects;

public class StatusRoleSuggesterTests
{
    [Theory]
    // Plain work
    [InlineData("In Progress", StatusRole.InWork)]
    [InlineData("Development", StatusRole.InWork)]
    [InlineData("Implementing", StatusRole.InWork)]
    [InlineData("В роботі", StatusRole.InWork)]
    [InlineData("", StatusRole.InWork)]
    // Waiting, English
    [InlineData("Code Review", StatusRole.Waiting)]
    [InlineData("In Review", StatusRole.Waiting)]
    [InlineData("QA", StatusRole.Waiting)]
    [InlineData("Waiting for QA", StatusRole.Waiting)]
    [InlineData("Blocked", StatusRole.Waiting)]
    [InlineData("On Hold", StatusRole.Waiting)]
    [InlineData("Pending approval", StatusRole.Waiting)]
    [InlineData("Testing", StatusRole.Waiting)]
    [InlineData("Ready for Test", StatusRole.Waiting)]
    // Case does not matter
    [InlineData("code review", StatusRole.Waiting)]
    [InlineData("BLOCKED", StatusRole.Waiting)]
    // Waiting, Ukrainian
    [InlineData("Очікує рев'ю", StatusRole.Waiting)]
    [InlineData("Блокер: чекаємо API", StatusRole.Waiting)]
    [InlineData("Ревʼю коду", StatusRole.Waiting)]
    [InlineData("На ревью", StatusRole.Waiting)]
    [InlineData("Тестування", StatusRole.Waiting)]
    [InlineData("Заблоковано", StatusRole.Waiting)]
    [InlineData("Заблокований", StatusRole.Waiting)]
    [InlineData("Розблоковано", StatusRole.InWork)]
    // The pattern is anchored at the start of a word: "test" inside a word is not a hit
    [InlineData("Latest", StatusRole.InWork)]
    [InlineData("Contest", StatusRole.InWork)]
    [InlineData("Preview", StatusRole.InWork)]
    [InlineData("Backlog grooming", StatusRole.InWork)]
    public void Suggest_InProgress_DependsOnTheName(string name, StatusRole expected)
        => StatusRoleSuggester.Suggest(TrackerCategory.InProgress, name).ShouldBe(expected);

    [Theory]
    [InlineData(TrackerCategory.ToDo, "To Do")]
    [InlineData(TrackerCategory.ToDo, "Waiting")]
    [InlineData(TrackerCategory.ToDo, "Blocked")]
    [InlineData(TrackerCategory.Done, "Done")]
    [InlineData(TrackerCategory.Done, "Reviewed and closed")]
    [InlineData(TrackerCategory.Unknown, "Mystery")]
    [InlineData(TrackerCategory.Unknown, "In Progress")]
    public void Suggest_OtherCategories_AreNeverCounted(TrackerCategory category, string name)
        => StatusRoleSuggester.Suggest(category, name).ShouldBe(StatusRole.NotCounted);
}
