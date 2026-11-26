using Planner.Domain.Issues;

namespace Planner.Application.Abstractions.Trackers.Models;

/// <summary>
/// One change in the history of an issue. <see cref="Field"/> is a normalized name (see <see cref="TrackerFields"/>),
/// <see cref="FieldId"/> the tracker's raw id of the field. For <c>assignee</c> only <see cref="ToId"/> (an account id, <c>null</c> = unassigned)
/// is meaningful; <c>storyPoints</c> carries a number in the invariant culture or <c>null</c>; list fields (<c>labels</c>, <c>components</c>)
/// carry comma-separated values. No names or emails of people. Changes of statuses are not reported: Planner does not follow them.
/// </summary>
public sealed record TrackerChange(
    DateTimeOffset At,
    string FieldId,
    string Field,
    string? FromId,
    string? From,
    string? ToId,
    string? To,
    string? AuthorId);

/// <summary>
/// An issue as every tracker adapter reports it, with the history of the fields Planner follows. The current fields (<c>Summary</c>,
/// <c>Components</c> ...) may differ from the <see cref="Snapshot"/>, which is what the issue looked like when it was created.
/// <see cref="Changes"/> are in chronological order. <see cref="IsDone"/> is the tracker's own "done" category; <see cref="CompletedAt"/>
/// the completion date (resolution date, else the date the category became done; never the last update) and only for a done issue,
/// <see cref="CompletionBeforeCreated"/> says the tracker gave a date earlier than the creation (it is not used).
/// The only fields about time are <see cref="OriginalEstimateMinutes"/> and <see cref="TimeSpentMinutes"/> (the total of the logged time,
/// nothing by author): that is all the target time is made of.
/// </summary>
public sealed record TrackerIssue(
    string ExternalId,
    string Key,
    string IssueType,
    string? Priority,
    string? ParentKey,
    string Summary,
    string DescriptionPlain,
    IReadOnlyList<string> Components,
    IReadOnlyList<string> Labels,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool IsDone,
    DateTimeOffset? CompletedAt,
    bool CompletionBeforeCreated,
    string? Resolution,
    int? OriginalEstimateMinutes,
    int? TimeSpentMinutes,
    decimal? StoryPoints,
    CreationSnapshot Snapshot,
    SnapshotQuality SnapshotQuality,
    string? InitialAssigneeId,
    decimal? InitialStoryPoints,
    IReadOnlyCollection<string> BotAccountIds,
    IReadOnlyList<TrackerChange> Changes);
