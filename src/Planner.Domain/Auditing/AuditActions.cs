namespace Planner.Domain.Auditing;

/// <summary>Action names of the audit log (docs/DATABASE.md, 4.17). <c>sprint_forecast.created</c> belongs to a later plan.</summary>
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
    public const string StatusMappingChanged = "status_mapping.changed";
    public const string ComplexityMappingChanged = "complexity_mapping.changed";
    public const string CalendarChanged = "calendar.changed";
    public const string ParametersChanged = "parameters.changed";
    public const string MemberAdded = "member.added";
    public const string MemberRoleChanged = "member.role_changed";
    public const string MemberRemoved = "member.removed";
    public const string SyncRequested = "sync.requested";
    public const string TrackerLinkConfirmed = "tracker_link.confirmed";
    public const string TrackerLinkRemoved = "tracker_link.removed";
    public const string PredictionUnlinked = "prediction.unlinked";
    public const string ProjectDeleted = "project.deleted";

    public static IReadOnlyList<string> All { get; } =
    [
        ProjectCreated, PredictionCreated, PredictionRecalculated, AnalogExcluded, AnalogIncluded, AnalogHintChanged,
        AnalogAddedManually, PredictionLinked, StatusMappingChanged, ComplexityMappingChanged, CalendarChanged,
        ParametersChanged, MemberAdded, MemberRoleChanged, MemberRemoved, SyncRequested, TrackerLinkConfirmed,
        TrackerLinkRemoved, PredictionUnlinked, ProjectDeleted,
    ];
}
