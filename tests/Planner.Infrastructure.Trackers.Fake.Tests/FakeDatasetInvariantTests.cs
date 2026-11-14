using System.Text.RegularExpressions;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Domain.Projects;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>What must hold for every generated issue, whatever the random numbers were (plan 05, "Інваріанти").</summary>
public partial class FakeDatasetInvariantTests
{
    private static readonly Dictionary<string, string> StatusNames = new()
    {
        ["1"] = "To Do",
        ["2"] = "In Progress",
        ["3"] = "Code Review",
        ["4"] = "QA",
        ["5"] = "Blocked",
        ["6"] = "Done",
        ["7"] = "In Testing",
    };

    [GeneratedRegex(@"^(acc-[1-6]|bot-automation)$")]
    private static partial Regex AccountId();

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void Completions_FallInsideTheEighteenMonthsBeforeTheAnchor(string key)
    {
        var from = FakeDatasetSpec.AnchorDate.AddMonths(-18);

        foreach (var issue in DatasetAccess.Completed(key))
        {
            var completedAt = issue.CompletedAt();

            completedAt.ShouldNotBeNull(issue.Key);
            completedAt!.Value.ShouldBeLessThan(FakeDatasetSpec.AnchorDate, issue.Key);
            completedAt.Value.ShouldBeGreaterThanOrEqualTo(from, issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void Changes_AreChronological_AndNotBeforeTheCreation(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            issue.Changes.Select(change => change.At).ShouldBe(issue.Changes.Select(change => change.At).Order(), issue.Key);
            issue.Changes.ShouldAllBe(change => change.At >= issue.CreatedAt, issue.Key);
            issue.UpdatedAt.ShouldBeGreaterThanOrEqualTo(issue.Changes.Select(change => change.At).Append(issue.CreatedAt).Max(), issue.Key);
            issue.UpdatedAt.ShouldBeLessThan(FakeDatasetSpec.AnchorDate, issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void StatusChain_IsConsistent_FromTheInitialToTheCurrentStatus(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            var moves = issue.Changes.Where(change => change.Field == TrackerFields.Status).ToArray();

            issue.InitialStatus.ShouldBe(new TrackerStatusRef("1", "To Do"), issue.Key);
            var expectedFrom = issue.InitialStatus.ExternalId;
            foreach (var move in moves)
            {
                move.FromId.ShouldBe(expectedFrom, issue.Key);
                move.FieldId.ShouldBe("status", issue.Key);
                move.From.ShouldBe(StatusNames[move.FromId!], issue.Key);
                move.To.ShouldBe(StatusNames[move.ToId!], issue.Key);
                move.ToId.ShouldNotBe(move.FromId, issue.Key);
                expectedFrom = move.ToId!;
            }

            issue.CurrentStatus.ExternalId.ShouldBe(expectedFrom, issue.Key);
            issue.CurrentStatus.Name.ShouldBe(StatusNames[expectedFrom], issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void CompletedMeansTheDoneCategory_AndOnlyThenThereIsAResolution(string key)
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs(key))
        {
            var completed = truth.Category != FakeIssueCategory.Open;

            (issue.CurrentStatusCategory == TrackerCategory.Done).ShouldBe(completed, issue.Key);
            (issue.CurrentStatus.ExternalId == DatasetAccess.DoneId).ShouldBe(completed, issue.Key);
            (issue.Resolution is not null).ShouldBe(completed, issue.Key);
            issue.CurrentStatusCategory.ShouldBe(
                issue.CurrentStatus.ExternalId switch { "1" => TrackerCategory.ToDo, "6" => TrackerCategory.Done, _ => TrackerCategory.InProgress },
                issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void AssigneeChain_IsConsistent_AndNeverNamesTheBot(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            issue.BotAccountIds.ShouldContain("bot-automation", issue.Key);
            issue.InitialAssigneeId.ShouldBeNull(issue.Key);

            var previous = issue.InitialAssigneeId;
            foreach (var change in issue.Changes.Where(change => change.Field == TrackerFields.Assignee))
            {
                change.FieldId.ShouldBe("assignee", issue.Key);
                change.FromId.ShouldBe(previous, issue.Key);
                change.ToId.ShouldNotBeNull(issue.Key);
                change.ToId.ShouldNotBe("bot-automation", issue.Key);
                change.ToId.ShouldNotBe(previous, issue.Key);
                previous = change.ToId;
            }
        }
    }

    [Fact]
    public void Bot_AuthorsAboutAFifthOfTheMovesFromCodeReviewToQa_AndNothingElseOfWork()
    {
        var moves = DatasetAccess.Project("DEMO").Issues
            .SelectMany(issue => issue.Changes)
            .Where(IsCheckMove)
            .ToArray();

        moves.Length.ShouldBeGreaterThan(250);
        ((double)moves.Count(move => move.AuthorId == "bot-automation") / moves.Length).ShouldBe(0.20, 0.06);
        DatasetAccess.Project("DEMO").Issues.SelectMany(issue => issue.Changes)
            .Where(change => change.AuthorId == "bot-automation")
            .ShouldAllBe(change => IsCheckMove(change));
    }

    /// <summary>The move from Code Review to QA (or to the historical In Testing).</summary>
    private static bool IsCheckMove(TrackerChange change)
        => change.Field == TrackerFields.Status && change.FromId == "3" && change.ToId is "4" or "7";

    private static bool IsInvariantNumberOrNull(string? text)
        => text is null || decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _);

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void Model_HoldsNoNamesOrEmails_OnlyAccountIds(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            var ids = issue.Changes.Select(change => change.AuthorId)
                .Concat(issue.Changes.Where(change => change.Field == TrackerFields.Assignee).SelectMany(change => new[] { change.FromId, change.ToId }))
                .Concat(issue.BotAccountIds)
                .Append(issue.InitialAssigneeId)
                .Where(id => id is not null);

            ids.ShouldAllBe(id => AccountId().IsMatch(id!), issue.Key);

            // Names of people would appear in the free text columns of an assignee change; there are none.
            issue.Changes.Where(change => change.Field == TrackerFields.Assignee).ShouldAllBe(change => change.From == null && change.To == null, issue.Key);
            (issue.Summary + issue.DescriptionPlain).ShouldNotContain("@", Case.Sensitive, issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void Timestamps_AreWholeMinutesInUtc(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            foreach (var at in issue.Changes.Select(change => change.At).Append(issue.CreatedAt).Append(issue.UpdatedAt))
            {
                at.Offset.ShouldBe(TimeSpan.Zero, issue.Key);
                (at.Ticks % TimeSpan.TicksPerMinute).ShouldBe(0, issue.Key);
            }
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void WorkStarts_InsideTheWorkingWindow_OnAMultipleOfFiveMinutes(string key)
    {
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            var start = issue.Changes.FirstOrDefault(change => change.Field == TrackerFields.Status && change.FromId == "1" && change.ToId == "2");
            if (start is null)
            {
                continue;
            }

            var local = TimeZoneInfo.ConvertTime(start.At, kyiv);
            local.DayOfWeek.ShouldNotBe(DayOfWeek.Saturday, issue.Key);
            local.DayOfWeek.ShouldNotBe(DayOfWeek.Sunday, issue.Key);
            (local.TimeOfDay >= TimeSpan.FromHours(9) && local.TimeOfDay < TimeSpan.FromHours(18)).ShouldBeTrue(issue.Key);
            (local.Minute % 5).ShouldBe(0, issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void Fields_UseOnlyTheNormalizedNames_AndStoryPointsAreInvariantNumbers(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            issue.Changes.ShouldAllBe(change => TrackerFields.All.Contains(change.Field), issue.Key);
            issue.Changes.Where(change => change.Field == TrackerFields.StoryPoints).ShouldAllBe(
                change => change.FieldId == "storyPoints" && IsInvariantNumberOrNull(change.To),
                issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void Issues_AreCompleteRecords(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            issue.Summary.ShouldNotBeNullOrWhiteSpace(issue.Key);
            issue.DescriptionPlain.ShouldNotBeNullOrWhiteSpace(issue.Key);
            issue.Priority.ShouldNotBeNull(issue.Key);
            issue.ParentKey.ShouldBeNull(issue.Key);
            issue.TimeSpentMinutes.ShouldBeNull(issue.Key);
            issue.Components.ShouldNotBeEmpty(issue.Key);
            issue.Labels.ShouldNotBeEmpty(issue.Key);
            Enum.IsDefined(issue.SnapshotQuality).ShouldBeTrue(issue.Key);
            issue.UpdatedAt.ShouldBeGreaterThanOrEqualTo(issue.CreatedAt, issue.Key);
        }
    }

    [Fact]
    public void ReopenedIssues_GoBackToWorkAfterDone_AndFinishThroughCodeReview()
    {
        foreach (var (issue, _) in DatasetAccess.Pairs("DEMO").Where(pair => pair.Truth.Reopened))
        {
            var path = issue.Changes.Where(change => change.Field == TrackerFields.Status).Select(change => change.ToId).ToArray();

            path.TakeLast(3).ShouldBe(["2", "3", "6"], issue.Key);
            path.Count(id => id == "6").ShouldBe(2, issue.Key);
        }
    }
}
