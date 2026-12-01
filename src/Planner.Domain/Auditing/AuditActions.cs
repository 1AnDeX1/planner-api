namespace Planner.Domain.Auditing;

/// <summary>
/// Action names of the audit log (docs/DATABASE.md, 4.17). The <c>sprint_plan.*</c> actions (plan 16) are private to the owner of the plan.
/// <c>status_mapping.changed</c> and <c>calendar.changed</c> were removed by plan 13 (there are no statuses or calendar any more); rows of
/// that kind written earlier are never shown.
/// </summary>
public static class AuditActions
{
    public const string ProjectCreated = "project.created";
    public const string PredictionCreated = "prediction.created";
    public const string PredictionRecalculated = "prediction.recalculated";
    public const string AnalogExcluded = "analog.excluded";
    public const string AnalogIncluded = "analog.included";
    public const string AnalogHintChanged = "analog.hint_changed";
    public const string AnalogAddedManually = "analog.added_manually";
    public const string PredictionLinked = "prediction.linked";
    public const string ComplexityMappingChanged = "complexity_mapping.changed";
    public const string ParametersChanged = "parameters.changed";
    public const string MemberAdded = "member.added";
    public const string MemberRoleChanged = "member.role_changed";
    public const string MemberRemoved = "member.removed";
    public const string SyncRequested = "sync.requested";
    public const string SyncScheduleChanged = "sync.schedule_changed";
    public const string TrackerLinkConfirmed = "tracker_link.confirmed";
    public const string TrackerLinkRemoved = "tracker_link.removed";
    public const string PredictionUnlinked = "prediction.unlinked";
    public const string ProjectDeleted = "project.deleted";
    public const string ConnectionIssueCreationEnabled = "connection.issue_creation_enabled";
    public const string ConnectionIssueCreationDisabled = "connection.issue_creation_disabled";
    public const string ForecastIssueCreated = "forecast.issue_created";
    public const string SprintPlanCreated = "sprint_plan.created";
    public const string SprintPlanUpdated = "sprint_plan.updated";
    public const string SprintPlanDeleted = "sprint_plan.deleted";

    public static IReadOnlyList<string> All { get; } =
    [
        ProjectCreated, PredictionCreated, PredictionRecalculated, AnalogExcluded, AnalogIncluded, AnalogHintChanged,
        AnalogAddedManually, PredictionLinked, ComplexityMappingChanged, ParametersChanged, MemberAdded, MemberRoleChanged,
        MemberRemoved, SyncRequested, TrackerLinkConfirmed, TrackerLinkRemoved, PredictionUnlinked, ProjectDeleted,
        ConnectionIssueCreationEnabled, ConnectionIssueCreationDisabled, ForecastIssueCreated,
        SprintPlanCreated, SprintPlanUpdated, SprintPlanDeleted, SyncScheduleChanged,
    ];
}
