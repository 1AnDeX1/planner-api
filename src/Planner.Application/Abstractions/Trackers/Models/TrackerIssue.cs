using Planner.Domain.Issues;
using Planner.Domain.Projects;

namespace Planner.Application.Abstractions.Trackers.Models;

/// <summary>A status as an issue refers to it: the tracker's own id and the name it had.</summary>
public sealed record TrackerStatusRef(string ExternalId, string Name);

/// <summary>
/// One change in the history of an issue. <see cref="Field"/> is a normalized name (see <see cref="TrackerFields"/>),
/// <see cref="FieldId"/> the tracker's raw id of the field. For <c>status</c> the ids and names are those of the statuses;
/// for <c>assignee</c> only <see cref="ToId"/> (an account id, <c>null</c> = unassigned) is meaningful; <c>storyPoints</c> carries a number in the
/// invariant culture or <c>null</c>; list fields (<c>labels</c>, <c>components</c>) carry comma-separated values. No names or emails of people.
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
/// An issue as every tracker adapter reports it, with its history. The current fields (<c>Summary</c>, <c>Components</c> ...) may differ from
/// the <see cref="Snapshot"/>, which is what the issue looked like when it was created. <see cref="Changes"/> are in chronological order
/// and describe the whole life of the issue; the status chain they form starts at <see cref="InitialStatus"/> and ends at <see cref="CurrentStatus"/>.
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
    string? Resolution,
    int? OriginalEstimateMinutes,
    int? TimeSpentMinutes,
    decimal? StoryPoints,
    TrackerStatusRef CurrentStatus,
    TrackerCategory CurrentStatusCategory,
    CreationSnapshot Snapshot,
    SnapshotQuality SnapshotQuality,
    TrackerStatusRef InitialStatus,
    string? InitialAssigneeId,
    decimal? InitialStoryPoints,
    IReadOnlyCollection<string> BotAccountIds,
    IReadOnlyList<TrackerChange> Changes);
