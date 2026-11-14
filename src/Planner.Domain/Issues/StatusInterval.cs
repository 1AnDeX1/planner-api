using Planner.Domain.Common;

namespace Planner.Domain.Issues;

/// <summary>
/// A stay of an issue in a project status by one assignee (docs/DATABASE.md, 4.8). Stored without a role: the role is read from
/// the status, so changing the mapping recalculates active time without the tracker. Changed only through <see cref="Issue"/>.
/// </summary>
public sealed class StatusInterval : Entity
{
    /// <summary>For ORM materialization only.</summary>
    private StatusInterval()
    {
    }

    internal StatusInterval(Guid issueId, int seq, IntervalDraft draft) : base(Ids.New())
    {
        IssueId = issueId;
        Seq = seq;
        ProjectStatusId = draft.StatusId;
        StartAt = draft.StartAt.ToUniversalTime();
        EndAt = draft.EndAt?.ToUniversalTime();
        PersonId = draft.PersonId;
    }

    public Guid IssueId { get; private set; }

    /// <summary>The position in the history of the issue, from 0.</summary>
    public int Seq { get; private set; }

    public Guid ProjectStatusId { get; private set; }

    public DateTimeOffset StartAt { get; private set; }

    /// <summary>Null for the open (current) interval.</summary>
    public DateTimeOffset? EndAt { get; private set; }

    public Guid? PersonId { get; private set; }

    internal IntervalDraft ToDraft() => new(ProjectStatusId, StartAt, EndAt, PersonId);
}
