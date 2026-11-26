using System.Text.RegularExpressions;
using Planner.Application.Abstractions.Trackers.Models;
using Planner.Infrastructure.Trackers.Fake.Data;
using Planner.Infrastructure.Trackers.Fake.Tests.Support;

namespace Planner.Infrastructure.Trackers.Fake.Tests;

/// <summary>What must hold for every generated issue, whatever the random numbers were (plan 05, "Інваріанти", redrawn by plan 13).</summary>
public partial class FakeDatasetInvariantTests
{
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
            issue.CompletedAt.ShouldNotBeNull(issue.Key);
            issue.CompletedAt!.Value.ShouldBeLessThan(FakeDatasetSpec.AnchorDate, issue.Key);
            issue.CompletedAt.Value.ShouldBeGreaterThanOrEqualTo(from, issue.Key);
            issue.CompletedAt.Value.ShouldBeGreaterThanOrEqualTo(issue.CreatedAt, issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void IsDone_IsTheOnlyThingThatGivesACompletionDateAndAResolution(string key)
    {
        foreach (var (issue, truth) in DatasetAccess.Pairs(key))
        {
            var completed = truth.Category != FakeIssueCategory.Open;

            issue.IsDone.ShouldBe(completed, issue.Key);
            (issue.CompletedAt is not null).ShouldBe(completed, issue.Key);
            (issue.Resolution is not null).ShouldBe(completed, issue.Key);
            issue.CompletionBeforeCreated.ShouldBeFalse(issue.Key);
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
    public void TheModelHasNoStatusAtAll_AndChangesFollowOnlyTheFieldsPlannerFollows(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            issue.Changes.ShouldAllBe(change => TrackerFields.All.Contains(change.Field), issue.Key);
            issue.Changes.ShouldNotContain(change => change.FieldId == "status", issue.Key);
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
            foreach (var at in issue.Changes.Select(change => change.At).Append(issue.CreatedAt).Append(issue.UpdatedAt).Concat(issue.CompletedAt is { } done ? [done] : []))
            {
                at.Offset.ShouldBe(TimeSpan.Zero, issue.Key);
                (at.Ticks % TimeSpan.TicksPerMinute).ShouldBe(0, issue.Key);
            }
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void Fields_UseOnlyTheNormalizedNames_AndStoryPointsAreInvariantNumbers(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            issue.Changes.Where(change => change.Field == TrackerFields.StoryPoints).ShouldAllBe(
                change => change.FieldId == "storyPoints" && IsInvariantNumberOrNull(change.To),
                issue.Key);
        }
    }

    [Theory]
    [InlineData("DEMO")]
    [InlineData("SMALL")]
    public void TheOnlyTimeTheTrackerReports_IsTheTotalWorklogAndTheEstimate_WholeMinutesAboveZero(string key)
    {
        foreach (var issue in DatasetAccess.Project(key).Issues)
        {
            issue.TimeSpentMinutes.ShouldBeNullOrPositive(issue.Key);
            issue.OriginalEstimateMinutes.ShouldBeNullOrPositive(issue.Key);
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
            issue.Components.ShouldNotBeEmpty(issue.Key);
            issue.Labels.ShouldNotBeEmpty(issue.Key);
            Enum.IsDefined(issue.SnapshotQuality).ShouldBeTrue(issue.Key);
            issue.UpdatedAt.ShouldBeGreaterThanOrEqualTo(issue.CreatedAt, issue.Key);
        }
    }
}

internal static class InvariantAssertions
{
    public static void ShouldBeNullOrPositive(this int? value, string message)
    {
        if (value is { } minutes)
        {
            minutes.ShouldBeGreaterThan(0, message);
        }
    }
}
