namespace Planner.Infrastructure.Persistence.Rows;

/// <summary>
/// The row of <c>planner.issue_raw_history</c>. A persistence type, not a domain one: the history is not part of the
/// <c>Issue</c> aggregate and is only stored and read back whole.
/// </summary>
public sealed class IssueRawHistoryRow
{
    public Guid IssueId { get; set; }

    /// <summary>The cleaned list of changes as JSON (jsonb in the database).</summary>
    public string Payload { get; set; } = "[]";

    public string SourceVersion { get; set; } = string.Empty;

    public DateTimeOffset FetchedAt { get; set; }
}
