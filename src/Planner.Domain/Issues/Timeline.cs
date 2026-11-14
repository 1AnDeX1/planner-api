namespace Planner.Domain.Issues;

/// <summary>A move of the issue to a status.</summary>
public sealed record StatusTransition(DateTimeOffset At, Guid ToStatusId);

/// <summary>A change of the assignee; <c>null</c> means "unassigned".</summary>
public sealed record AssigneeChange(DateTimeOffset At, Guid? PersonId);

/// <summary>A stay in a status by one assignee; <c>EndAt == null</c> is the open (current) interval.</summary>
public sealed record IntervalDraft(Guid StatusId, DateTimeOffset StartAt, DateTimeOffset? EndAt, Guid? PersonId);
