using Planner.Domain.Issues.ActiveTime;
using Planner.Domain.Projects;

namespace Planner.Domain.Issues;

/// <summary>Everything <see cref="Issue.Recalculate"/> needs from the project, loaded once for a whole batch of issues.</summary>
public sealed record RecalcContext(
    IReadOnlyDictionary<Guid, StatusInfo> Statuses,
    WorkCalendar Calendar,
    EligibilitySettings Eligibility,
    int MappingVersion,
    ISet<Guid> BotPersonIds);
