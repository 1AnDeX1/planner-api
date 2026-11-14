namespace Planner.Domain.Issues;

/// <summary>
/// One change from the tracker's history, cleaned for storage in <c>issue_raw_history.payload</c>.
/// <paramref name="Field"/> is the normalized name set by the adapter: status, assignee, storyPoints, summary, description,
/// labels, components, issueType, priority, resolution. Names and e-mails of people are never stored,
/// only <paramref name="AuthorPersonId"/> (the id of a <c>tracker_person</c>).
/// </summary>
public sealed record RawChange(
    DateTimeOffset At,
    string? FieldId,
    string Field,
    string? FromId,
    string? From,
    string? ToId,
    string? To,
    Guid? AuthorPersonId);
